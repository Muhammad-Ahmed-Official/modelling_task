// Queueing calculator core: M/M/1, M/M/c, M/G/1, M/G/c, G/G/1, G/G/c.
//   M/M/1  exact formulas
//   M/M/c  Erlang C
//   M/G/1  Pollaczek-Khinchin
//   M/G/c  Allen-Cunneen approximation
//   G/G/1  Kingman approximation
//   G/G/c  Allen-Cunneen approximation
// Returns the steps as data (formula + substitution + value) so the UI can show the working.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QueueApp.Core;

public record Step(string Symbol, string Formula, string Substitution, string Value, string Unit);

public record Result(
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Model = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<Step>? Steps = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Metrics? Metrics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Method = null);

/// Headline numbers. Rates are per output unit, times in the output unit.
/// Lq/Wq/L/W/P0 are null when the system is unstable.
/// Pc = Erlang C probability of waiting (M/M/c, M/G/c, G/G/c); Ca2/Cs2 = squared coefficients of variation.
public record Metrics(double Lambda, double Mu, double Rho, int Servers = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Lq = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Wq = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? L = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? W = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? P0 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Pc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Ca2 = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Cs2 = null);

/// Thrown for invalid input; message is shown to the user.
public class InputException(string message) : Exception(message);

/// General = any distribution given only by its mean and variance (simulated as a moment-matched gamma).
public enum DistKind { Exponential, Gamma, Uniform, Normal, Deterministic, General }

/// A parsed distribution. In the calculator all times are in minutes;
/// the simulator uses the same record with times in its own time unit.
public record DistSpec(DistKind Kind, double Mean, double Var,
    double K = 0, double Theta = 0, double Min = 0, double Max = 0);

/// Model: "MM1" | "MMC" | "MG1" | "MGC" | "GG1" | "GGC" ; Unit: 1 = hours, 2 = minutes, 3 = seconds
public record ParsedInput(string Model, int Unit, DistSpec Arrival, DistSpec Service, int Servers = 1);

public static class QueueCalculator
{
    public const int MaxServers = 50;

    /// Unit conversions (e.g. 0.009 hr -> 0.54 min) can leave ρ a hair below 1 when it is exactly 1,
    /// so anything within this tolerance of 1 is treated as unstable.
    public const double Epsilon = 1e-9;
    public static bool IsUnstable(double rho) => rho >= 1.0 - Epsilon;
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

    // Returns time in minutes for a value given in minutes (1), hours (2) or seconds (3)
    static double ToMinutes(double v, int unit) => unit switch { 1 => v, 2 => v * 60.0, _ => v / 60.0 };

    // Converts a rate OR a mean time to MEAN TIME in minutes
    // o: 1 = rate per hour, 2 = rate per minute, 3 = mean minutes, 4 = mean hours,
    //    5 = rate per second, 6 = mean seconds
    static double MeanTime(int o, double v) => o switch
    {
        1 => 60.0 / v,
        2 => 1.0 / v,
        3 => v,
        4 => v * 60.0,
        5 => 1.0 / (60.0 * v),
        _ => v / 60.0,
    };

    /// Minutes per output unit (1 = hours, 2 = minutes, 3 = seconds)
    public static double MinutesPerUnit(int u) => u switch { 1 => 60.0, 2 => 1.0, _ => 1.0 / 60.0 };
    public static string UnitName(int u) => u switch { 1 => "hours", 2 => "minutes", _ => "seconds" };

    static string CustUnit(double v) => Math.Abs(v - 1.0) < 1e-9 ? "customer" : "customers";

    /// Erlang C for c servers and offered load a = λ/μ (< c).
    /// P0 = [ Σ_{n=0}^{c-1} aⁿ/n! + (aᶜ/c!)·c/(c-a) ]⁻¹ ,  Pc = (aᶜ/c!)·c/(c-a)·P0
    public static (double P0, double Pc) ErlangC(double a, int c)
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
    public static Result Calculate(ParsedInput p)
    {
        string model = p.Model;
        int u = p.Unit;
        int c = IsMulti(model) ? p.Servers : 1;
        DistSpec A = p.Arrival, S = p.Service;
        var steps = new List<Step>();
        void Show(string symbol, string formula, string subst, double val, string unit) =>
            steps.Add(new Step(symbol, formula, subst, Fmt(val), unit));

        string name = ModelName(model, c);
        double f = MinutesPerUnit(u); // minutes per output unit
        string tu = UnitName(u);

        // convert to output unit
        double ma = A.Mean / f, ms = S.Mean / f;
        double va = A.Var / (f * f), vs = S.Var / (f * f);
        double lam = 1.0 / ma, mu = 1.0 / ms;
        double rho = lam / (c * mu);

        string sl = Fmt(lam), sm = Fmt(mu), sr = Fmt(rho), sc = c.ToString(Inv);
        string per = "customers per " + tu[..^1];
        Show("λ", "1/E[inter-arrival time]", "1/" + Fmt(ma), lam, per);
        Show("μ", "1/E[service time]", "1/" + Fmt(ms), mu, per);
        if (c == 1) Show("ρ", "λ/μ", sl + "/" + sm, rho, "");
        else Show("ρ", "λ/(c·μ)", sl + "/(" + sc + "·" + sm + ")", rho, "");

        // Formula sheet rows for one distribution: its pdf, mean and variance (all in the output unit).
        void DistSteps(string sub, DistSpec d, double mean, double var)
        {
            string X = sub == "a" ? "A" : "S";
            string who = sub == "a" ? "inter-arrival time" : "service time";
            string E = "E[" + X + "]", V = "σ" + sub + "²", mS = Fmt(mean), u2 = tu + "²";
            void Pdf(string formula, string subst, string label) =>
                steps.Add(new Step("f(x)", formula, subst, label, who));
            switch (d.Kind)
            {
                case DistKind.Normal:
                {
                    double sd = Math.Sqrt(var);
                    Pdf("(1/(σ·√(2π)))·e^(−(x−μ)²/(2σ²))", "μ = " + mS + ", σ = " + Fmt(sd), "Normal");
                    Show(E, "μ", mS, mean, tu);
                    Show(V, "σ²", Fmt(sd) + "²", var, u2);
                    break;
                }
                case DistKind.Uniform:
                {
                    string a = Fmt(d.Min / f), b = Fmt(d.Max / f);
                    Pdf("1/(b−a),  a ≤ x ≤ b", "a = " + a + ", b = " + b, "Uniform");
                    Show(E, "(a+b)/2", "(" + a + "+" + b + ")/2", mean, tu);
                    Show(V, "(b−a)²/12", "(" + b + "−" + a + ")²/12", var, u2);
                    break;
                }
                case DistKind.Gamma:
                {
                    string k = Fmt(d.K), th = Fmt(d.Theta / f);
                    Pdf("x^(k−1)·e^(−x/θ) / (Γ(k)·θ^k)", "k = " + k + ", θ = " + th, "Gamma");
                    Show(E, "k·θ", k + "·" + th, mean, tu);
                    Show(V, "k·θ²", k + "·" + th + "²", var, u2);
                    break;
                }
                case DistKind.Exponential:
                {
                    string r = Fmt(1 / mean);
                    Pdf("r·e^(−r·x),  r = 1/E[" + X + "]", "r = " + r, "Exponential");
                    Show(E, "1/r", "1/" + r, mean, tu);
                    Show(V, "E[" + X + "]²", mS + "²", var, u2);
                    break;
                }
                case DistKind.Deterministic:
                    Pdf("X = constant", "X = " + mS, "Constant");
                    Show(E, "constant", mS, mean, tu);
                    Show(V, "0 (no variation)", "", var, u2);
                    break;
                default: // General: mean and variance given directly
                    Show(E, "given", mS, mean, tu);
                    Show(V, "given", "", var, u2);
                    break;
            }
        }

        if (IsUnstable(rho))
            return new Result(false, name, tu, steps, Error:
                "The system is unstable: utilization ρ = " + Fmt(rho) +
                " is not below 1, so the queue grows without limit and no steady state exists.",
                Metrics: new Metrics(lam, mu, rho, c));

        Metrics m;
        string method;
        switch (model)
        {
            case "MM1":
            {
                double Lq = rho * rho / (1 - rho);
                double L = rho / (1 - rho);
                double W = 1 / (mu - lam);
                double Wq = rho / (mu - lam);
                Show("L", "ρ/(1-ρ)", sr + "/(1-" + sr + ")", L, CustUnit(L));
                Show("Lq", "ρ²/(1-ρ)", sr + "²/(1-" + sr + ")", Lq, CustUnit(Lq));
                Show("W", "1/(μ-λ)", "1/(" + sm + "-" + sl + ")", W, tu);
                Show("Wq", "ρ/(μ-λ)", sr + "/(" + sm + "-" + sl + ")", Wq, tu);
                Show("P₀", "1-ρ", "1-" + sr, 1 - rho, "");
                m = new Metrics(lam, mu, rho, 1, Lq, Wq, L, W, 1 - rho);
                method = "Classical M/M/1 queue (exact formulas)";
                break;
            }
            case "MMC":
            {
                double a = lam / mu;
                var (P0, Pc) = ErlangC(a, c);
                double Lq = Pc * rho / (1 - rho);
                double Wq = Lq / lam;
                double W = Wq + 1 / mu;
                double L = lam * W;
                string sa = Fmt(a);
                Show("a", "λ/μ", sl + "/" + sm, a, "");
                Show("P₀", "[Σₙ₌₀^(c-1) aⁿ/n! + (aᶜ/c!)·c/(c-a)]⁻¹", "a = " + sa + ", c = " + sc, P0, "");
                Show("Pc", "(aᶜ/c!)·c/(c-a)·P₀", "(" + sa + "^" + sc + "/" + sc + "!)·" + sc + "/(" + sc + "-" + sa + ")·" + Fmt(P0), Pc, "");
                Show("Lq", "Pc·ρ/(1-ρ)", Fmt(Pc) + "·" + sr + "/(1-" + sr + ")", Lq, CustUnit(Lq));
                Show("Wq", "Lq/λ", Fmt(Lq) + "/" + sl, Wq, tu);
                Show("W", "Wq + 1/μ", Fmt(Wq) + " + 1/" + sm, W, tu);
                Show("L", "λ·W", sl + "·" + Fmt(W), L, CustUnit(L));
                m = new Metrics(lam, mu, rho, c, Lq, Wq, L, W, P0, Pc);
                method = $"M/M/{c} queue with the Erlang C formula (exact)";
                break;
            }
            case "MG1":
            {
                double Lq = (lam * lam * vs + rho * rho) / (2 * (1 - rho));
                double Wq = Lq / lam;
                double W = Wq + 1.0 / mu;
                double L = lam * W;
                DistSteps("s", S, ms, vs);
                Show("Lq", "(λ²·σs² + ρ²)/(2(1-ρ))",
                     "(" + sl + "²·" + Fmt(vs) + " + " + sr + "²)/(2(1-" + sr + "))", Lq, CustUnit(Lq));
                Show("Wq", "Lq/λ", Fmt(Lq) + "/" + sl, Wq, tu);
                Show("W", "Wq + 1/μ", Fmt(Wq) + " + 1/" + sm, W, tu);
                Show("L", "λ·W", sl + "·" + Fmt(W), L, CustUnit(L));
                Show("P₀", "1-ρ", "1-" + sr, 1 - rho, "");
                m = new Metrics(lam, mu, rho, 1, Lq, Wq, L, W, 1 - rho);
                method = "Pollaczek-Khinchin formula (exact)";
                break;
            }
            case "GGC":
            {
                double Ca2 = va / (ma * ma);
                double Cs2 = vs / (ms * ms);
                double a = lam / mu;
                var (P0, Pc) = ErlangC(a, c);
                double WqMM = Pc / (c * mu - lam);
                double Wq = WqMM * (Ca2 + Cs2) / 2;
                double Lq = lam * Wq;
                double W = Wq + ms;
                double L = lam * W;
                string sa = Fmt(a);
                DistSteps("a", A, ma, va);
                DistSteps("s", S, ms, vs);
                Show("Ca²", "σa²/E[A]²", Fmt(va) + "/" + Fmt(ma) + "²", Ca2, "");
                Show("Cs²", "σs²/E[S]²", Fmt(vs) + "/" + Fmt(ms) + "²", Cs2, "");
                Show("a", "λ/μ", sl + "/" + sm, a, "");
                Show("P₀", "[Σₙ₌₀^(c-1) aⁿ/n! + (aᶜ/c!)·c/(c-a)]⁻¹", "a = " + sa + ", c = " + sc, P0, "");
                Show("Pc", "(aᶜ/c!)·c/(c-a)·P₀", "(" + sa + "^" + sc + "/" + sc + "!)·" + sc + "/(" + sc + "-" + sa + ")·" + Fmt(P0), Pc, "");
                Show("Wq(M/M/c)", "Pc/(c·μ-λ)", Fmt(Pc) + "/(" + sc + "·" + sm + "-" + sl + ")", WqMM, tu);
                Show("Wq", "Wq(M/M/c)·(Ca²+Cs²)/2", Fmt(WqMM) + "·(" + Fmt(Ca2) + "+" + Fmt(Cs2) + ")/2", Wq, tu);
                Show("Lq", "λ·Wq", sl + "·" + Fmt(Wq), Lq, CustUnit(Lq));
                Show("W", "Wq + 1/μ", Fmt(Wq) + " + 1/" + sm, W, tu);
                Show("L", "λ·W", sl + "·" + Fmt(W), L, CustUnit(L));
                m = new Metrics(lam, mu, rho, c, Lq, Wq, L, W, P0, Pc, Ca2: Ca2, Cs2: Cs2);
                method = $"G/G/{c} queue (Allen-Cunneen approximation)";
                break;
            }
            case "MGC":
            {
                double Cs2 = vs / (ms * ms);
                double a = lam / mu;
                var (P0, Pc) = ErlangC(a, c);
                double WqMM = Pc / (c * mu - lam);
                double Wq = WqMM * (1 + Cs2) / 2;
                double Lq = lam * Wq;
                double W = Wq + ms;
                double L = lam * W;
                string sa = Fmt(a);
                DistSteps("s", S, ms, vs);
                Show("Cs²", "σs²/E[S]²", Fmt(vs) + "/" + Fmt(ms) + "²", Cs2, "");
                Show("a", "λ/μ", sl + "/" + sm, a, "");
                Show("P₀", "[Σₙ₌₀^(c-1) aⁿ/n! + (aᶜ/c!)·c/(c-a)]⁻¹", "a = " + sa + ", c = " + sc, P0, "");
                Show("Pc", "(aᶜ/c!)·c/(c-a)·P₀", "(" + sa + "^" + sc + "/" + sc + "!)·" + sc + "/(" + sc + "-" + sa + ")·" + Fmt(P0), Pc, "");
                Show("Wq(M/M/c)", "Pc/(c·μ-λ)", Fmt(Pc) + "/(" + sc + "·" + sm + "-" + sl + ")", WqMM, tu);
                Show("Wq", "Wq(M/M/c)·(1+Cs²)/2", Fmt(WqMM) + "·(1+" + Fmt(Cs2) + ")/2", Wq, tu);
                Show("Lq", "λ·Wq", sl + "·" + Fmt(Wq), Lq, CustUnit(Lq));
                Show("W", "Wq + 1/μ", Fmt(Wq) + " + 1/" + sm, W, tu);
                Show("L", "λ·W", sl + "·" + Fmt(W), L, CustUnit(L));
                m = new Metrics(lam, mu, rho, c, Lq, Wq, L, W, P0, Pc, Cs2: Cs2);
                method = $"M/G/{c} queue (Allen-Cunneen approximation)";
                break;
            }
            default: // GG1
            {
                double Ca2 = va / (ma * ma);
                double Cs2 = vs / (ms * ms);
                double Wq = (rho / (1 - rho)) * ((Ca2 + Cs2) / 2) * ms;
                double Lq = lam * Wq;
                double W = Wq + ms;
                double L = lam * W;
                DistSteps("a", A, ma, va);
                DistSteps("s", S, ms, vs);
                Show("Ca²", "σa²/E[A]²", Fmt(va) + "/" + Fmt(ma) + "²", Ca2, "");
                Show("Cs²", "σs²/E[S]²", Fmt(vs) + "/" + Fmt(ms) + "²", Cs2, "");
                Show("Wq", "(ρ/(1-ρ))·((Ca²+Cs²)/2)·E[S]",
                     "(" + sr + "/(1-" + sr + "))·((" + Fmt(Ca2) + "+" + Fmt(Cs2) + ")/2)·" + Fmt(ms), Wq, tu);
                Show("Lq", "λ·Wq", sl + "·" + Fmt(Wq), Lq, CustUnit(Lq));
                Show("W", "Wq + 1/μ", Fmt(Wq) + " + 1/" + sm, W, tu);
                Show("L", "λ·W", sl + "·" + Fmt(W), L, CustUnit(L));
                Show("P₀", "1-ρ", "1-" + sr, 1 - rho, "");
                m = new Metrics(lam, mu, rho, 1, Lq, Wq, L, W, 1 - rho, Ca2: Ca2, Cs2: Cs2);
                method = "Kingman's approximation";
                break;
            }
        }
        return new Result(true, name, tu, steps, Metrics: m, Method: method);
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

    // dist: exponential/poisson -> rate or mean; gamma -> k, theta; uniform -> min, max;
    //       normal -> mean, sd; deterministic -> value; general -> mean, variance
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
                string m = GetString(p, "mode", pp);
                int o = m switch
                {
                    "ratePerHour" => 1,
                    "ratePerMinute" => 2,
                    "meanMinutes" => 3,
                    "meanHours" => 4,
                    "ratePerSecond" => 5,
                    "meanSeconds" => 6,
                    _ => throw new InputException(
                        pp + "mode must be one of ratePerHour, ratePerMinute, ratePerSecond, " +
                        "meanHours, meanMinutes, meanSeconds"),
                };
                double mean = MeanTime(o, GetPositive(p, "value", pp));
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
            case "deterministic":
            {
                double v = ToMinutes(GetPositive(p, "value", pp), GetTimeUnit(p, "unit", pp));
                return new DistSpec(DistKind.Deterministic, v, 0);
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
    public static ParsedInput Parse(JsonElement j)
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

        string[] markov = ["exponential", "poisson"];
        string[] generalService = ["exponential", "gamma", "uniform", "normal", "deterministic", "general"];
        string[] generalArrival = ["poisson", "exponential", "gamma", "uniform", "normal", "deterministic", "general"];

        var a = Field(j, "arrival", "");
        var sv = Field(j, "service", "");
        return model switch
        {
            "MM1" or "MMC" => new(model, unit, ParseDist(a, "arrival", markov), ParseDist(sv, "service", markov), servers),
            "MG1" or "MGC" => new(model, unit, ParseDist(a, "arrival", markov), ParseDist(sv, "service", generalService), servers),
            _ => new(model, unit, ParseDist(a, "arrival", generalArrival), ParseDist(sv, "service", generalService), servers),
        };
    }
}
