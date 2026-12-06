// Queueing calculator core: M/M/1, M/M/c, M/G/1, M/G/c, G/G/1, G/G/c.
//   M/M/1  exact formulas
//   M/M/c  Erlang C
//   M/G/1  Pollaczek-Khinchin
//   M/G/c  Allen-Cunneen approximation
//   G/G/1  Kingman approximation
//   G/G/c  Allen-Cunneen approximation

using System.Globalization;
using System.Text.Json;

namespace QueueApp.Core;

/// Ok = false means the system is unstable (ρ ≥ 1); Error then explains why.
public record Result(bool Ok, string Model, string Unit, Metrics Metrics, string? Error = null);

/// Headline numbers. Rates are per output unit, times in the output unit.
/// Lq/Wq/L/W/P0 are null when the system is unstable.
/// Pc = Erlang C probability of waiting (M/M/c, M/G/c, G/G/c only).
public record Metrics(double Lambda, double Mu, double Rho, int Servers = 1,
    double? Lq = null, double? Wq = null, double? L = null, double? W = null,
    double? P0 = null, double? Pc = null);

/// Thrown for invalid input; message is shown to the user.
public class InputException(string message) : Exception(message);

/// General = any distribution given only by its mean and variance (simulated as a normal distribution).
public enum DistKind { Exponential, Gamma, Uniform, Normal, General }

/// A parsed distribution. In the calculator all times are in minutes;
/// the simulator uses the same record with times in its own time unit.
public record DistSpec(DistKind Kind, double Mean, double Var,
    double K = 0, double Theta = 0, double Min = 0, double Max = 0);

/// Model: "MM1" | "MMC" | "MG1" | "MGC" | "GG1" | "GGC" ; Unit (output): 1 = hours, 2 = minutes, 3 = seconds
internal record ParsedInput(string Model, int Unit, DistSpec Arrival, DistSpec Service, int Servers = 1);

public static class QueueCalculator
{
    public const int MaxServers = 50;

    /// Unit conversions (e.g. 0.009 hr -> 0.54 min) can leave ρ a hair below 1 when it is exactly 1,
    /// so anything within this tolerance of 1 is treated as unstable.
    public const double Epsilon = 1e-9;
    static bool IsUnstable(double rho) => rho >= 1.0 - Epsilon;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// `digits` decimal places; a non-zero value too small to show that way (it would print as 0)
    /// gets 2 significant figures instead, e.g. Decimals(0.0042, 2) = "0.0042".
    public static string Decimals(double v, int digits)
    {
        if (v != 0 && double.IsFinite(v) && Math.Abs(v) < 0.5 * Math.Pow(10, -digits))
        {
            int dec = Math.Min(15, 1 - (int)Math.Floor(Math.Log10(Math.Abs(v))));
            string t = v.ToString("F" + dec, Inv).TrimEnd('0');
            return t.EndsWith(".") ? t[..^1] : t;
        }
        // round half up (0.125 -> 0.13), as done by hand; .NET's "F" format alone would give 0.12
        if (double.IsFinite(v) && digits <= 15) v = Math.Round(v, digits, MidpointRounding.AwayFromZero);
        return v.ToString("F" + digits, Inv);
    }

    // 32.00 -> 32 , 0.125 -> 0.13 , 0.25 -> 0.25 , 0.0042 -> 0.0042 (2 decimals; small values are not shown as 0)
    public static string Fmt(double v)
    {
        string s = Decimals(v, 2);
        if (s.Contains('.'))
        {
            s = s.TrimEnd('0');
            if (s.EndsWith(".")) s = s.Substring(0, s.Length - 1);
        }
        if (s == "-0") s = "0";
        return s;
    }

    public static bool IsMulti(string model) => model is "MMC" or "MGC" or "GGC";

    public static string ModelName(string model, int c) => model switch
    {
        "MM1" => "M/M/1",
        "MMC" => $"M/M/{c}",
        "MG1" => "M/G/1",
        "MGC" => $"M/G/{c}",
        "GG1" => "G/G/1",
        _ => $"G/G/{c}",
    };

    // Input time unit: 1 = minutes, 2 = hours, 3 = seconds (see GetTimeUnit). Returns the time in minutes.
    static double ToMinutes(double v, int unit) => unit switch { 1 => v, 2 => v * 60.0, _ => v / 60.0 };

    /// Minutes per output unit (1 = hours, 2 = minutes, 3 = seconds)
    static double MinutesPerUnit(int u) => u switch { 1 => 60.0, 2 => 1.0, _ => 1.0 / 60.0 };
    static string UnitName(int u) => u switch { 1 => "hours", 2 => "minutes", _ => "seconds" };

    /// Erlang C for c servers and offered load a = λ/μ (< c).
    /// P0 = [ Σ_{n=0}^{c-1} aⁿ/n! + (aᶜ/c!)·c/(c-a) ]⁻¹ ,  Pc = (aᶜ/c!)·c/(c-a)·P0
    static (double P0, double Pc) ErlangC(double a, int c)
    {
        double sum = 0, term = 1; // term = aⁿ/n!
        for (int n = 0; n < c; n++) { sum += term; term *= a / (n + 1); }
        double tail = term * c / (c - a); // term is now aᶜ/c!
        double p0 = 1.0 / (sum + tail);
        return (p0, tail * p0);
    }

    // ------------------------------------------------------------------
    // Pure calculation: no I/O.
    // ------------------------------------------------------------------
    static Result Calculate(ParsedInput p)
    {
        string model = p.Model;
        int c = IsMulti(model) ? p.Servers : 1;
        DistSpec A = p.Arrival, S = p.Service;

        string name = ModelName(model, c);
        double f = MinutesPerUnit(p.Unit); // minutes per output unit
        string tu = UnitName(p.Unit);

        // convert to output unit
        double ma = A.Mean / f, ms = S.Mean / f;
        double va = A.Var / (f * f), vs = S.Var / (f * f);
        double lam = 1.0 / ma, mu = 1.0 / ms;   // λ = 1/E[A], μ = 1/E[S]
        double rho = lam / (c * mu);            // ρ = λ/(c·μ)

        if (IsUnstable(rho))
            return new Result(false, name, tu, new Metrics(lam, mu, rho, c), Error:
                "The system is unstable: utilization ρ = " + Fmt(rho) +
                " is not below 1, so the queue grows without limit and no steady state exists.");

        Metrics m;
        switch (model)
        {
            case "MM1":
            {
                double Lq = rho * rho / (1 - rho);   // ρ²/(1-ρ)
                double L = rho / (1 - rho);          // ρ/(1-ρ)
                double W = 1 / (mu - lam);           // 1/(μ-λ)
                double Wq = rho / (mu - lam);        // ρ/(μ-λ)
                m = new Metrics(lam, mu, rho, 1, Lq, Wq, L, W, 1 - rho);
                break;
            }
            case "MMC":
            {
                var (P0, Pc) = ErlangC(lam / mu, c);
                double Lq = Pc * rho / (1 - rho);    // Pc·ρ/(1-ρ)
                double Wq = Lq / lam;
                double W = Wq + 1 / mu;
                double L = lam * W;
                m = new Metrics(lam, mu, rho, c, Lq, Wq, L, W, P0, Pc);
                break;
            }
            case "MG1":
            {
                double Lq = (lam * lam * vs + rho * rho) / (2 * (1 - rho)); // Pollaczek-Khinchin
                double Wq = Lq / lam;
                double W = Wq + 1.0 / mu;
                double L = lam * W;
                m = new Metrics(lam, mu, rho, 1, Lq, Wq, L, W, 1 - rho);
                break;
            }
            case "MGC":
            {
                double Cs2 = vs / (ms * ms);
                var (P0, Pc) = ErlangC(lam / mu, c);
                double WqMM = Pc / (c * mu - lam);   // Wq of M/M/c
                double Wq = WqMM * (1 + Cs2) / 2;    // Allen-Cunneen with Ca² = 1
                double Lq = lam * Wq;
                double W = Wq + ms;
                double L = lam * W;
                m = new Metrics(lam, mu, rho, c, Lq, Wq, L, W, P0, Pc);
                break;
            }
            case "GG1":
            {
                double Ca2 = va / (ma * ma);
                double Cs2 = vs / (ms * ms);
                double Wq = (rho / (1 - rho)) * ((Ca2 + Cs2) / 2) * ms; // Kingman
                double Lq = lam * Wq;
                double W = Wq + ms;
                double L = lam * W;
                m = new Metrics(lam, mu, rho, 1, Lq, Wq, L, W, 1 - rho);
                break;
            }
            default: // GGC
            {
                double Ca2 = va / (ma * ma);
                double Cs2 = vs / (ms * ms);
                var (P0, Pc) = ErlangC(lam / mu, c);
                double WqMM = Pc / (c * mu - lam);   // Wq of M/M/c
                double Wq = WqMM * (Ca2 + Cs2) / 2;  // Allen-Cunneen
                double Lq = lam * Wq;
                double W = Wq + ms;
                double L = lam * W;
                m = new Metrics(lam, mu, rho, c, Lq, Wq, L, W, P0, Pc);
                break;
            }
        }
        return new Result(true, name, tu, m);
    }

    // ------------------------------------------------------------------
    // JSON -> input (throws InputException with a user-facing message)
    // ------------------------------------------------------------------

    static JsonElement Field(JsonElement obj, string key, string path)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var v))
            throw new InputException("Missing field: " + path + key);
        return v;
    }

    static string GetString(JsonElement obj, string key, string path)
    {
        var v = Field(obj, key, path);
        if (v.ValueKind != JsonValueKind.String) throw new InputException(path + key + " must be a string");
        return v.GetString()!;
    }

    static double GetNumber(JsonElement obj, string key, string path, bool allowZero)
    {
        var v = Field(obj, key, path);
        if (v.ValueKind != JsonValueKind.Number) throw new InputException(path + key + " must be a number");
        double d = v.GetDouble();
        if (!double.IsFinite(d) || d < 0 || (!allowZero && d == 0))
            throw new InputException(path + key + (allowZero ? " must be 0 or more" : " must be a number greater than 0"));
        return d;
    }

    static double GetPositive(JsonElement obj, string key, string path) => GetNumber(obj, key, path, false);

    static int GetTimeUnit(JsonElement obj, string key, string path)
    {
        string s = GetString(obj, key, path);
        if (s == "minute") return 1;
        if (s == "hour") return 2;
        if (s == "second") return 3;
        throw new InputException(path + key + " must be \"hour\", \"minute\" or \"second\"");
    }

    // dist: exponential/poisson -> mean time; gamma -> k, theta; uniform -> min, max;
    //       normal -> mean, sd; general -> mean, variance
    static DistSpec ParseDist(JsonElement j, string who, string[] allowed)
    {
        string path = who + ".";
        string d = GetString(j, "dist", path);
        if (!allowed.Contains(d))
            throw new InputException(path + "dist \"" + d + "\" is not allowed here (allowed: " +
                                     string.Join(", ", allowed) + ")");
        var p = Field(j, "params", path);
        if (p.ValueKind != JsonValueKind.Object) throw new InputException(path + "params must be an object");
        string pp = path + "params.";

        switch (d)
        {
            case "exponential" or "poisson":
            {
                int u = GetString(p, "mode", pp) switch
                {
                    "meanMinutes" => 1,
                    "meanHours" => 2,
                    "meanSeconds" => 3,
                    _ => throw new InputException(pp + "mode must be one of meanHours, meanMinutes, meanSeconds"),
                };
                double mean = ToMinutes(GetPositive(p, "value", pp), u);
                return new DistSpec(DistKind.Exponential, mean, mean * mean); // exponential: σ² = mean²
            }
            case "gamma":
            {
                double k = GetPositive(p, "k", pp);
                double th = ToMinutes(GetPositive(p, "theta", pp), GetTimeUnit(p, "thetaUnit", pp));
                return new DistSpec(DistKind.Gamma, k * th, k * th * th, K: k, Theta: th);
            }
            case "normal":
            {
                int u = GetTimeUnit(p, "unit", pp);
                double mean = ToMinutes(GetPositive(p, "mean", pp), u);
                double sd = ToMinutes(GetNumber(p, "sd", pp, true), u);
                return new DistSpec(DistKind.Normal, mean, sd * sd);
            }
            case "general":
            {
                int u = GetTimeUnit(p, "unit", pp);
                double mean = ToMinutes(GetPositive(p, "mean", pp), u);
                double f = ToMinutes(1, u);
                double var = GetNumber(p, "variance", pp, true) * f * f; // unit² -> minutes²
                return new DistSpec(DistKind.General, mean, var);
            }
            default: // uniform
            {
                double mn = GetNumber(p, "min", pp, true); // Uniform(0, b) is valid: min may be 0
                double mx = GetPositive(p, "max", pp);
                int u = GetTimeUnit(p, "unit", pp);
                mn = ToMinutes(mn, u);
                mx = ToMinutes(mx, u);
                if (!(mx > mn)) throw new InputException(pp + "max must be greater than min");
                return new DistSpec(DistKind.Uniform, (mx + mn) / 2.0, (mx - mn) * (mx - mn) / 12.0, Min: mn, Max: mx);
            }
        }
    }

    /// Parse + calculate. Throws InputException for invalid input.
    public static Result Run(JsonElement j) => Calculate(Parse(j));

    /// Parse and validate a request. Throws InputException for invalid input.
    static ParsedInput Parse(JsonElement j)
    {
        if (j.ValueKind != JsonValueKind.Object) throw new InputException("Input must be a JSON object");
        string model = GetString(j, "model", "");
        if (model is not ("MM1" or "MMC" or "MG1" or "MGC" or "GG1" or "GGC"))
            throw new InputException("model must be \"MM1\", \"MMC\", \"MG1\", \"MGC\", \"GG1\" or \"GGC\"");
        int unit = GetString(j, "outputUnit", "") switch
        {
            "hour" => 1,
            "minute" => 2,
            "second" => 3,
            _ => throw new InputException("outputUnit must be \"hour\", \"minute\" or \"second\""),
        };

        int servers = 1;
        if (IsMulti(model))
        {
            var s = Field(j, "servers", "");
            if (s.ValueKind != JsonValueKind.Number || !s.TryGetInt32(out servers) || servers < 1 || servers > MaxServers)
                throw new InputException($"servers must be a whole number from 1 to {MaxServers}");
        }

        // M arrivals are Poisson, M service is exponential; G allows any of the listed distributions
        string[] poisson = ["poisson"], exponential = ["exponential"];
        string[] generalService = ["exponential", "gamma", "uniform", "normal", "general"];
        string[] generalArrival = ["poisson", "gamma", "uniform", "normal", "general"];

        var a = Field(j, "arrival", "");
        var sv = Field(j, "service", "");
        return model switch
        {
            "MM1" or "MMC" => new(model, unit, ParseDist(a, "arrival", poisson), ParseDist(sv, "service", exponential), servers),
            "MG1" or "MGC" => new(model, unit, ParseDist(a, "arrival", poisson), ParseDist(sv, "service", generalService), servers),
            _ => new(model, unit, ParseDist(a, "arrival", generalArrival), ParseDist(sv, "service", generalService), servers),
        };
    }
}
