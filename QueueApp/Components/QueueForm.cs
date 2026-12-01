using System.Globalization;
using System.Text.Json;
using QueueApp.Core;

namespace QueueApp.Components;

/// Inputs for one distribution (arrivals or service), kept as raw text from the fields.
public class DistState(string dist)
{
    public string Dist = dist;
    public string Kind = "mean";  // always mean time (rate input removed)
    public string Value = "", K = "", Theta = "", Min = "", Max = "";
    public string Mean = "", Sd = "", Var = "", Const = "";
    /// One time unit for the whole box ("hour" | "minute" | "second"); kept when the distribution changes.
    public string Unit = "hour";

    // API mode, e.g. ratePerHour, meanSeconds
    public string Mode => Kind == "rate" ? "ratePer" + Cap(Unit) : "mean" + Cap(Unit) + "s";
    static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];
}

public record DistOpts(string[]? Arrival, string[]? Service);

/// Inputs of the Queueing Model (calculator) page, one per browser tab / circuit.
public class QueueForm
{
    public static readonly (string Value, string Label)[] Models =
        [("MM1", "M/M/1"), ("MMC", "M/M/c"), ("MG1", "M/G/1"), ("MGC", "M/G/c"), ("GG1", "G/G/1"), ("GGC", "G/G/c")];

    public static readonly Dictionary<string, string> DistLabels = new()
    {
        ["poisson"] = "Poisson", ["exponential"] = "Exponential",
        ["gamma"] = "Gamma", ["uniform"] = "Uniform", ["normal"] = "Normal",
        ["deterministic"] = "Constant", ["general"] = "Mean & var",
    };

    static readonly string[] GeneralService = ["exponential", "gamma", "uniform", "normal", "deterministic", "general"];
    static readonly string[] GeneralArrival = ["poisson", "gamma", "uniform", "normal", "deterministic", "general"];

    // null = fixed (Poisson arrivals / exponential service), no choice shown
    public static readonly Dictionary<string, DistOpts> DistOptions = new()
    {
        ["MM1"] = new(null, null),
        ["MMC"] = new(null, null),
        ["MG1"] = new(null, GeneralService),
        ["MGC"] = new(null, GeneralService),
        ["GG1"] = new(GeneralArrival, GeneralService),
        ["GGC"] = new(GeneralArrival, GeneralService),
    };

    public static readonly (string Value, string Label)[] OutputUnits =
        [("hour", "Hours"), ("minute", "Minutes"), ("second", "Seconds")];
    public static readonly (string Value, string Label)[] InputKinds = [("rate", "Rate"), ("mean", "Mean time")];
    public static readonly (string Value, string Label)[] RateUnits =
        [("hour", "/ hr"), ("minute", "/ min"), ("second", "/ sec")];
    public static readonly (string Value, string Label)[] TimeUnits =
        [("hour", "hr"), ("minute", "min"), ("second", "sec")];

    public string Model = "MM1";
    public string OutputUnit = "hour";
    public string Servers = "2";
    public DistState Arrival = new("poisson");
    public DistState Service = new("exponential");
    public bool Submitted;

    /// Last calculator result, kept so it survives switching pages.
    public Result? CalcResult;

    public DistOpts Opts => DistOptions[Model];
    public bool Multi => QueueCalculator.IsMulti(Model);

    public static double? Positive(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
        && double.IsFinite(n) && n > 0 ? n : null;

    public static double? NonNegative(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
        && double.IsFinite(n) && n >= 0 ? n : null;

    public static int? WholeNumber(string s, int min, int max) =>
        int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? n : null;

    public bool Bad(string v) => Submitted && Positive(v) is null;
    public bool BadNonNeg(string v) => Submitted && NonNegative(v) is null;
    public bool ServersBad => Submitted && WholeNumber(Servers, 1, QueueCalculator.MaxServers) is null;

    public void ChangeModel(string m)
    {
        Model = m;
        static void Fix(DistState d, string[]? allowed, string fixedDist) =>
            d.Dist = allowed is null ? fixedDist : allowed.Contains(d.Dist) ? d.Dist : allowed[0];
        Fix(Arrival, DistOptions[m].Arrival, "poisson");
        Fix(Service, DistOptions[m].Service, "exponential");
        Submitted = false;
        CalcResult = null;
    }

    public void Reset()
    {
        Model = "MM1"; OutputUnit = "hour"; Servers = "2";
        Arrival = new("poisson"); Service = new("exponential");
        Submitted = false;
        CalcResult = null;
    }

    /// Validates the fields and builds the API request, or returns an error message.
    public (JsonElement? Request, string? Error) Build()
    {
        Submitted = true;
        int servers = 1;
        if (Multi)
        {
            if (WholeNumber(Servers, 1, QueueCalculator.MaxServers) is not { } c)
                return (null, $"Number of servers (c): enter a whole number from 1 to {QueueCalculator.MaxServers}.");
            servers = c;
        }
        var a = BuildParams(Arrival, "Arrival Process");
        if (a is string ea) return (null, ea);
        var s = BuildParams(Service, "Service Process");
        if (s is string es) return (null, es);

        return (JsonSerializer.SerializeToElement(new
        {
            model = Model,
            outputUnit = OutputUnit,
            servers,
            arrival = new { dist = Arrival.Dist, @params = a },
            service = new { dist = Service.Dist, @params = s },
        }), null);
    }

    static object BuildParams(DistState d, string label)
    {
        string BadMsg(string f) => $"{label}: the {f} must be greater than 0.";
        string BadNeg(string f) => $"{label}: the {f} must be 0 or more.";
        switch (d.Dist)
        {
            case "exponential" or "poisson":
                if (Positive(d.Value) is not { } value) return BadMsg("value");
                return new { mode = d.Mode, value };
            case "gamma":
                if (Positive(d.K) is not { } k) return BadMsg("shape k");
                if (Positive(d.Theta) is not { } theta) return BadMsg("scale θ");
                return new { k, theta, thetaUnit = d.Unit };
            case "normal":
                if (Positive(d.Mean) is not { } mean) return BadMsg("mean");
                if (NonNegative(d.Sd) is not { } sd) return BadNeg("standard deviation σ");
                return new { mean, sd, unit = d.Unit };
            case "deterministic":
                if (Positive(d.Const) is not { } cv) return BadMsg("constant time");
                return new { value = cv, unit = d.Unit };
            case "general":
                if (Positive(d.Mean) is not { } gm) return BadMsg("mean");
                if (NonNegative(d.Var) is not { } variance) return BadNeg("variance σ²");
                return new { mean = gm, variance, unit = d.Unit };
            default:
                if (NonNegative(d.Min) is not { } min) return BadNeg("min");
                if (Positive(d.Max) is not { } max) return BadMsg("max");
                if (max <= min) return $"{label}: the max must be greater than the min.";
                return new { min, max, unit = d.Unit };
        }
    }
}

/// Simulator settings and last run, kept so they survive switching pages.
public class SimState
{
    public static readonly (string Value, string Label)[] Models = QueueForm.Models;

    /// General (G) distribution choices, the same as on the Queueing Model page.
    public static readonly string[] GeneralArrival = ["poisson", "gamma", "uniform", "normal", "general"];
    public static readonly string[] GeneralService = ["exponential", "gamma", "uniform", "normal", "general"];

    /// The simulator draws gamma times as −θ·ln(RN₁·…·RNₖ), so k must be a whole number.
    public const int MaxShape = 100;

    public string Model = "MM1";
    public string Unit = "hour";          // simulation time unit: hour | minute | second
    // all input boxes start empty
    public string Servers = "";
    public SimDist Arrival = new("poisson");
    public SimDist Service = new("exponential");
    public string Customers = "";
    public string Seed = "";
    public bool Round = true;
    /// Assign each customer a random priority 1–3 and serve by priority (non-preemptive).
    public bool Priority;

    public bool Submitted;
    public SimResult? Result;

    public void ChangeModel(string m)
    {
        Model = m;
        if (!GeneralArrival.Contains(Arrival.Dist)) Arrival.Dist = GeneralArrival[0];
        if (!GeneralService.Contains(Service.Dist)) Service.Dist = GeneralService[0];
        Submitted = false;
    }

    public void Reset()
    {
        Model = "MM1"; Unit = "hour"; Servers = "";
        Arrival = new("poisson");
        Service = new("exponential");
        Customers = ""; Seed = ""; Round = true; Priority = false;
        Submitted = false; Result = null;
    }
}

/// One simulator distribution, raw text from the fields.
/// Value = mean time (M, exponential, Poisson); the rest are the G parameters.
public class SimDist(string dist)
{
    public string Dist = dist;
    public string Value = "", K = "", Theta = "", Min = "", Max = "", Mean = "", Sd = "", Var = "";
    /// Unit of the times typed in this box ("hour" | "minute" | "second"); converted to the simulation unit.
    public string Unit = "hour";
}

/// Display formatting shared by the pages.
public static class Ui
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    // Small non-zero values get 2 significant figures instead of showing as 0 (see QueueCalculator.Decimals).
    public static string Pct(double? v) => v is { } d ? QueueCalculator.Decimals(d * 100, 2) + "%" : "–";
    public static string Num(double? v, int digits = 2) => v is { } d ? QueueCalculator.Decimals(d, digits) : "–";
    public static string Css(double v) => v.ToString("0.###", Inv);
    public static string Int(int v) => v.ToString("N0", Inv);
    /// Whole numbers without decimals, others with `digits` decimals.
    public static string Smart(double v, int digits = 2) =>
        Math.Abs(v - Math.Round(v)) < 1e-9 ? Math.Round(v).ToString("0", Inv) : QueueCalculator.Decimals(v, digits);

    // "hours" -> "hr", "minutes" -> "min", "seconds" -> "sec"
    public static string Short(string? unit) => unit switch
    {
        "minutes" or "minute" => "min", "seconds" or "second" => "sec", _ => "hr",
    };
    public static string UnitWord(string? unit) => unit switch
    {
        "minutes" => "minutes", "seconds" => "seconds", _ => "hours",
    };
    public static string Per(string? unit) => unit switch
    {
        "minutes" => "per minute", "seconds" => "per second", _ => "per hour",
    };

    static double SecondsPer(string unit) => unit switch
    {
        "minutes" or "minute" => 60, "seconds" or "second" => 1, _ => 3600,
    };

    /// Converts a time from one unit to another ("hour" | "minute" | "second", singular or plural).
    public static double ConvertTime(double v, string from, string to) => v * SecondsPer(from) / SecondsPer(to);

    /// A time value shown in the two other units, e.g. "= 30.0 min · 1800.0 sec".
    public static string OtherUnits(double? v, string? unit)
    {
        if (v is not { } d || unit is null) return "";
        double secs = d * SecondsPer(unit);
        var parts = new List<string>();
        foreach (var u in new[] { "hours", "minutes", "seconds" })
            if (Short(u) != Short(unit)) parts.Add($"{Num(secs / SecondsPer(u))} {Short(u)}");
        return "= " + string.Join(" · ", parts);
    }
}
