// Test harness for the Queueing Model calculator (QueueApp/Core/QueueCalculator.cs).
// Run:  dotnet run --project tests/QueueApp.Tests
//
// Every expected value comes from somewhere other than the code under test:
//   1. hand-worked textbook examples (numbers written out below),
//   2. an independent "oracle" re-implementation using the textbook forms
//      (factorials for M/M/c, E[S²] form of Pollaczek-Khinchin, ...),
//   3. identities that must hold whatever the formula (Little's law, model reductions).

using System.Text.Json;
using QueueApp.Components;
using QueueApp.Core;

int pass = 0, fail = 0;
var sections = new List<(string Name, int Pass, int Fail)>();
string current = "";
int secPass = 0, secFail = 0;

void Section(string name)
{
    if (current != "") sections.Add((current, secPass, secFail));
    current = name; secPass = 0; secFail = 0;
    Console.WriteLine($"\n== {name} ==");
}

void Check(string name, bool ok, string detail = "")
{
    if (ok) { pass++; secPass++; }
    else { fail++; secFail++; Console.WriteLine($"  FAIL {name} {detail}"); }
}

void Near(string name, double? actual, double expected, double rel = 1e-9)
{
    bool ok = actual is { } a && Math.Abs(a - expected) <= rel * Math.Max(1.0, Math.Abs(expected));
    Check(name, ok, $"actual={actual} expected={expected}");
}

// ---------------------------------------------------------------- request builders
// All dist means are given in MINUTES unless a unit is passed.
object Exp(double m, string mode = "meanMinutes") => new { dist = "exponential", @params = new { mode, value = m } };
object Poi(double m, string mode = "meanMinutes") => new { dist = "poisson", @params = new { mode, value = m } };
object Gam(double k, double th, string u = "minute") => new { dist = "gamma", @params = new { k, theta = th, thetaUnit = u } };
object Uni(double a, double b, string u = "minute") => new { dist = "uniform", @params = new { min = a, max = b, unit = u } };
object Gen(double m, double v, string u = "minute") => new { dist = "general", @params = new { mean = m, variance = v, unit = u } };
object Det(double v, string u = "minute") => new { dist = "deterministic", @params = new { value = v, unit = u } };
object Nor(double m, double sd, string u = "minute") => new { dist = "normal", @params = new { mean = m, sd, unit = u } };

JsonElement Req(string model, object arr, object svc, int c = 1, string unit = "minute") =>
    JsonSerializer.SerializeToElement(new { model, outputUnit = unit, servers = c, arrival = arr, service = svc });

Result Run(JsonElement j) => QueueCalculator.Run(j);

string? ErrorOf(JsonElement j)
{
    try { var r = Run(j); return r.Ok ? null : "UNSTABLE:" + r.Error; }
    catch (InputException e) { return e.Message; }
}

void Expect(string name, Result r, double lam, double mu, double rho, double L, double Lq, double W, double Wq,
            double? p0 = null, double? pc = null, double tol = 1e-6)
{
    Check(name + " ok", r.Ok, r.Error ?? "");
    if (!r.Ok) return;
    var m = r.Metrics!;
    Near(name + " λ", m.Lambda, lam, tol); Near(name + " μ", m.Mu, mu, tol); Near(name + " ρ", m.Rho, rho, tol);
    Near(name + " L", m.L, L, tol); Near(name + " Lq", m.Lq, Lq, tol);
    Near(name + " W", m.W, W, tol); Near(name + " Wq", m.Wq, Wq, tol);
    if (p0 is { } p) Near(name + " P0", m.P0, p, tol);
    if (pc is { } q) Near(name + " Pc", m.Pc, q, tol);
}

// ---------------------------------------------------------------- independent oracle
// Works in the OUTPUT unit. ma/ms = mean inter-arrival / service time, va/vs = variances.
static double Fact(int n) { double f = 1; for (int i = 2; i <= n; i++) f *= i; return f; }

static (double Lq, double Wq, double W, double L, double P0, double? Pc) Oracle(
    string model, double ma, double va, double ms, double vs, int c)
{
    double lam = 1 / ma, mu = 1 / ms, rho = lam / (c * mu);
    switch (model)
    {
        case "MM1":
        {
            double L = lam / (mu - lam), W = 1 / (mu - lam);
            double Wq = lam / (mu * (mu - lam)), Lq = lam * lam / (mu * (mu - lam));
            return (Lq, Wq, W, L, 1 - rho, null);
        }
        case "MMC" or "MGC" or "GGC":
        {
            // textbook factorial form: Lq = P0·aᶜ·ρ / (c!·(1-ρ)²)
            double a = lam / mu, s = 0;
            for (int n = 0; n < c; n++) s += Math.Pow(a, n) / Fact(n);
            double P0 = 1 / (s + Math.Pow(a, c) / (Fact(c) * (1 - rho)));
            double Pc = Math.Pow(a, c) / (Fact(c) * (1 - rho)) * P0;
            double LqMM = P0 * Math.Pow(a, c) * rho / (Fact(c) * Math.Pow(1 - rho, 2));
            double WqMM = LqMM / lam;
            double Ca2 = model == "GGC" ? va / (ma * ma) : 1;              // Poisson arrivals: Ca² = 1
            double Wq = model == "MMC" ? WqMM : WqMM * (Ca2 + vs / (ms * ms)) / 2; // Allen-Cunneen
            double W = Wq + ms;
            return (lam * Wq, Wq, W, lam * W, P0, Pc);
        }
        case "MG1":
        {
            double ES2 = vs + ms * ms;                     // E[S²]
            double Wq = lam * ES2 / (2 * (1 - rho));       // P-K, mean-wait form
            double W = Wq + ms;
            return (lam * Wq, Wq, W, lam * W, 1 - rho, null);
        }
        default: // GG1 Kingman
        {
            double Wq = rho / (1 - rho) * ((va / (ma * ma) + vs / (ms * ms)) / 2) * ms;
            double W = Wq + ms;
            return (lam * Wq, Wq, W, lam * W, 1 - rho, null);
        }
    }
}

// =====================================================================================
Section("1. Textbook examples (hand-worked values)");
// -------------------------------------------------------------------------------------
{
    // M/M/1: mean inter-arrival 3 min (λ=20/hr), mean service 2 min (μ=30/hr)
    // ρ=2/3, L=2, Lq=4/3, W=1/(30-20)=0.1 hr, Wq=(2/3)/10=1/15 hr, P0=1/3
    Expect("MM1 hours", Run(Req("MM1", Poi(3), Exp(2), unit: "hour")),
        20, 30, 2.0 / 3, 2, 4.0 / 3, 0.1, 1.0 / 15, p0: 1.0 / 3);
    // same in minutes: W = 6 min, Wq = 4 min
    Expect("MM1 minutes", Run(Req("MM1", Poi(3), Exp(2))),
        1.0 / 3, 0.5, 2.0 / 3, 2, 4.0 / 3, 6, 4, p0: 1.0 / 3);
    // same in seconds: W = 360 s, Wq = 240 s
    Expect("MM1 seconds", Run(Req("MM1", Poi(3), Exp(2), unit: "second")),
        1.0 / 180, 1.0 / 120, 2.0 / 3, 2, 4.0 / 3, 360, 240, p0: 1.0 / 3);

    // M/M/3: λ=10/hr (6 min), μ=4/hr (15 min). a=2.5, ρ=5/6
    // P0 = 1/(1+2.5+3.125+15.625) = 1/22.25 = 0.0449438, Pc = 15.625/22.25 = 0.7022472
    // Lq = Pc·ρ/(1-ρ) = 3.5112360, Wq = 0.3511236 hr, W = 0.6011236 hr, L = 6.0112360
    Expect("MMC c=3", Run(Req("MMC", Poi(6), Exp(15), 3, "hour")),
        10, 4, 5.0 / 6, 6.011235955, 3.511235955, 0.601123596, 0.351123596, p0: 1 / 22.25, pc: 15.625 / 22.25);

    // M/D/1 through M/G/1 with variance 0: λ=1/3, E[S]=2 → Lq = ρ²/(2(1-ρ)) = 2/3 (half of M/M/1)
    Expect("MG1 constant", Run(Req("MG1", Poi(3), Gen(2, 0))),
        1.0 / 3, 0.5, 2.0 / 3, 2.0 / 3 + 2.0 / 3, 2.0 / 3, 2 + 2, 2);

    // M/G/1 uniform service 1..3 min: E=2, σ²=1/3. Lq = (1/9·1/3 + 4/9)/(2/3) = 13/18
    Expect("MG1 uniform", Run(Req("MG1", Poi(3), Uni(1, 3))),
        1.0 / 3, 0.5, 2.0 / 3, 13.0 / 18 + 2.0 / 3, 13.0 / 18, 13.0 / 6 + 2, 13.0 / 6);

    // M/G/2: λ=1/min, service gamma k=2 θ=0.75 → E=1.5, σ²=1.125, Cs²=0.5; a=1.5, ρ=0.75
    // P0 = 1/7, Pc = 4.5/7; WqMM = Pc/(2·(2/3)-1) = 1.9285714; Wq = WqMM·1.5/2 = 1.4464286
    Expect("MGC c=2 gamma", Run(Req("MGC", Poi(1), Gam(2, 0.75), 2)),
        1, 2.0 / 3, 0.75, 1.446428571 + 1.5, 1.446428571, 1.446428571 + 1.5, 1.446428571, p0: 1.0 / 7, pc: 4.5 / 7);

    // G/G/1: arrivals uniform 2..6 (E=4, σ²=4/3, Ca²=1/12), service gamma k=4 θ=0.75 (E=3, σ²=2.25, Cs²=1/4)
    // ρ=0.75, Wq = 3·((1/12+1/4)/2)·3 = 1.5, Lq = 0.375, W = 4.5, L = 1.125
    // G/G/2: arrivals uniform 0.5..1.5 (E=1, σ²=1/12, Ca²=1/12), service gamma k=2 θ=0.75 (E=1.5, Cs²=0.5)
    // a=1.5, ρ=0.75, P0=1/7, Pc=4.5/7, WqMM=27/14; Wq = 27/14·(1/12+1/2)/2 = 27/14·7/24 = 0.5625
    Expect("GGC c=2 uniform/gamma", Run(Req("GGC", Uni(0.5, 1.5), Gam(2, 0.75), 2)),
        1, 2.0 / 3, 0.75, 0.5625 + 1.5, 0.5625, 0.5625 + 1.5, 0.5625, p0: 1.0 / 7, pc: 4.5 / 7);

    Expect("GG1 uniform/gamma", Run(Req("GG1", Uni(2, 6), Gam(4, 0.75))),
        0.25, 1.0 / 3, 0.75, 1.125, 0.375, 4.5, 1.5);
}

// =====================================================================================
Section("2. Random cases vs independent oracle (all 6 models)");
// -------------------------------------------------------------------------------------
{
    var rnd = new Random(12345);
    string[] units = ["hour", "minute", "second"];
    double MinutesPer(string u) => u switch { "hour" => 60, "minute" => 1, _ => 1.0 / 60 };

    // A random distribution with the given mean (minutes); returns (json, variance in minutes²)
    (object J, double Var) RandDist(double mean, string[] kinds)
    {
        string k = kinds[rnd.Next(kinds.Length)];
        switch (k)
        {
            case "poisson": return (Poi(mean), mean * mean);
            case "exponential": return (Exp(mean), mean * mean);
            case "gamma": { double sh = 0.2 + rnd.NextDouble() * 10; return (Gam(sh, mean / sh), sh * Math.Pow(mean / sh, 2)); }
            case "uniform": { double h = mean * rnd.NextDouble() * 0.99; return (Uni(mean - h, mean + h), 4 * h * h / 12); }
            default: { double v = rnd.NextDouble() * 3 * mean * mean; return (Gen(mean, v), v); }
        }
    }

    string[] M = ["poisson", "exponential"];
    string[] G = ["exponential", "gamma", "uniform", "general"];
    string[] GA = ["poisson", "gamma", "uniform", "general"];
    var spec = new Dictionary<string, (string[] A, string[] S, bool Multi)>
    {
        ["MM1"] = (M, M, false), ["MMC"] = (M, M, true), ["MG1"] = (M, G, false),
        ["MGC"] = (M, G, true), ["GG1"] = (GA, G, false), ["GGC"] = (GA, G, true),
    };

    foreach (var (model, (aKinds, sKinds, multi)) in spec)
    {
        int bad = 0;
        for (int t = 0; t < 2000; t++)
        {
            int c = multi ? 1 + rnd.Next(50) : 1;
            double rho = 0.01 + rnd.NextDouble() * 0.98;          // 0.01 .. 0.99
            double ms = 0.1 + rnd.NextDouble() * 100;             // minutes
            double ma = ms / (rho * c);
            var (aj, va) = RandDist(ma, aKinds);
            var (sj, vs) = RandDist(ms, sKinds);
            string u = units[rnd.Next(3)];
            double f = MinutesPer(u);

            var r = Run(Req(model, aj, sj, c, u));
            var o = Oracle(model, ma / f, va / (f * f), ms / f, vs / (f * f), c);
            var m = r.Metrics!;
            int before = fail;
            string tag = $"{model} #{t} c={c} ρ={rho:F4} {u}";
            Check(tag + " ok", r.Ok, r.Error ?? "");
            if (!r.Ok) { bad++; continue; }
            Near(tag + " ρ", m.Rho, rho, 1e-9);
            Near(tag + " λ", m.Lambda, f / ma, 1e-9);
            Near(tag + " μ", m.Mu, f / ms, 1e-9);
            Near(tag + " Lq", m.Lq, o.Lq, 1e-7); Near(tag + " Wq", m.Wq, o.Wq, 1e-7);
            Near(tag + " L", m.L, o.L, 1e-7); Near(tag + " W", m.W, o.W, 1e-7);
            Near(tag + " P0", m.P0, o.P0, 1e-7);
            if (o.Pc is { } pc) Near(tag + " Pc", m.Pc, pc, 1e-7);
            if (fail > before) bad++;
        }
        Console.WriteLine($"  {model}: 2000 random cases, {bad} mismatching");
    }
}

// =====================================================================================
Section("3. Identities: Little's law, ranges, ρ<1");
// -------------------------------------------------------------------------------------
{
    var rnd = new Random(777);
    foreach (var model in new[] { "MM1", "MMC", "MG1", "MGC", "GG1", "GGC" })
    {
        for (int t = 0; t < 1000; t++)
        {
            int c = QueueCalculator.IsMulti(model) ? 1 + rnd.Next(50) : 1;
            double rho = 0.001 + rnd.NextDouble() * 0.998, ms = 0.5 + rnd.NextDouble() * 30;
            object svc = model is "MM1" or "MMC" ? Exp(ms) : Gen(ms, rnd.NextDouble() * 4 * ms * ms);
            object arr = model is "GG1" or "GGC" ? Gen(ms / (rho * c), rnd.NextDouble() * 4 * Math.Pow(ms / (rho * c), 2)) : Poi(ms / (rho * c));
            var m = Run(Req(model, arr, svc, c)).Metrics!;
            string tag = $"{model} #{t}";
            Near(tag + " L=λW", m.L, m.Lambda * m.W!.Value, 1e-9);
            Near(tag + " Lq=λWq", m.Lq, m.Lambda * m.Wq!.Value, 1e-9);
            Near(tag + " W=Wq+1/μ", m.W, m.Wq!.Value + 1 / m.Mu, 1e-9);
            Near(tag + " L=Lq+λ/μ", m.L, m.Lq!.Value + m.Lambda / m.Mu, 1e-9);
            Near(tag + " ρ=λ/(cμ)", m.Rho, m.Lambda / (c * m.Mu), 1e-12);
            Check(tag + " ρ<1", m.Rho < 1);
            Check(tag + " no negatives", m.Lq >= 0 && m.Wq >= 0 && m.L > 0 && m.W > 0);
            Check(tag + " 0<P0≤1", m.P0 > 0 && m.P0 <= 1);
            if (m.Pc is { } pc) Check(tag + " 0≤Pc≤1", pc >= 0 && pc <= 1);
            Check(tag + " finite", double.IsFinite(m.L!.Value) && double.IsFinite(m.W!.Value));
        }
    }
}

// =====================================================================================
Section("4. Models must agree when they describe the same queue");
// -------------------------------------------------------------------------------------
{
    var rnd = new Random(99);
    for (int t = 0; t < 500; t++)
    {
        double ms = 0.5 + rnd.NextDouble() * 20, ma = ms / (0.02 + rnd.NextDouble() * 0.97);
        string u = new[] { "hour", "minute", "second" }[rnd.Next(3)];
        var mm1 = Run(Req("MM1", Poi(ma), Exp(ms), 1, u)).Metrics!;
        var all = new (string, Metrics)[]
        {
            ("MMC c=1", Run(Req("MMC", Poi(ma), Exp(ms), 1, u)).Metrics!),
            ("MG1 exp", Run(Req("MG1", Poi(ma), Exp(ms), 1, u)).Metrics!),
            ("MGC c=1 exp", Run(Req("MGC", Poi(ma), Exp(ms), 1, u)).Metrics!),
            ("GG1 poisson/exp", Run(Req("GG1", Poi(ma), Exp(ms), 1, u)).Metrics!),
            ("MG1 gamma k=1", Run(Req("MG1", Poi(ma), Gam(1, ms), 1, u)).Metrics!),
            ("GG1 general var=m²", Run(Req("GG1", Gen(ma, ma * ma), Gen(ms, ms * ms), 1, u)).Metrics!),
            ("GGC c=1 poisson/exp", Run(Req("GGC", Poi(ma), Exp(ms), 1, u)).Metrics!),
        };
        foreach (var (n, m) in all)
        {
            Near($"#{t} {n}=MM1 L", m.L, mm1.L!.Value, 1e-9);
            Near($"#{t} {n}=MM1 Wq", m.Wq, mm1.Wq!.Value, 1e-9);
            Near($"#{t} {n}=MM1 P0", m.P0, mm1.P0!.Value, 1e-9);
        }

        // General service: M/G/c with c=1 and G/G/1 with Poisson arrivals must equal M/G/1 (P-K)
        double vs = rnd.NextDouble() * 3 * ms * ms;
        var mg1 = Run(Req("MG1", Poi(ma), Gen(ms, vs), 1, u)).Metrics!;
        Near($"#{t} MGC(c=1)=MG1 Wq", Run(Req("MGC", Poi(ma), Gen(ms, vs), 1, u)).Metrics!.Wq, mg1.Wq!.Value, 1e-9);
        Near($"#{t} GG1(M)=MG1 Wq", Run(Req("GG1", Poi(ma), Gen(ms, vs), 1, u)).Metrics!.Wq, mg1.Wq!.Value, 1e-9);

        // G/G/c with c=1 = G/G/1 (Kingman), any arrival/service variance
        double va1 = rnd.NextDouble() * 3 * ma * ma;
        Near($"#{t} GGC(c=1)=GG1 Wq", Run(Req("GGC", Gen(ma, va1), Gen(ms, vs), 1, u)).Metrics!.Wq,
             Run(Req("GG1", Gen(ma, va1), Gen(ms, vs), 1, u)).Metrics!.Wq!.Value, 1e-9);

        // M/G/c with exponential service = M/M/c (Cs²=1)
        int c = 1 + rnd.Next(20);
        double mac = ms / (c * (0.02 + rnd.NextDouble() * 0.97));
        // G/G/c with Poisson arrivals = M/G/c (Ca²=1)
        Near($"#{t} GGC(M)=MGC c={c} Wq", Run(Req("GGC", Poi(mac), Gen(ms, vs), c, u)).Metrics!.Wq,
             Run(Req("MGC", Poi(mac), Gen(ms, vs), c, u)).Metrics!.Wq!.Value, 1e-9);
        Near($"#{t} MGC(exp)=MMC c={c} Wq", Run(Req("MGC", Poi(mac), Exp(ms), c, u)).Metrics!.Wq,
             Run(Req("MMC", Poi(mac), Exp(ms), c, u)).Metrics!.Wq!.Value, 1e-9);
    }
    // More variable service → longer wait (M/D/1 < M/M/1 < high variance)
    double w0 = Run(Req("MG1", Poi(3), Gen(2, 0))).Metrics!.Wq!.Value;
    double w1 = Run(Req("MG1", Poi(3), Exp(2))).Metrics!.Wq!.Value;
    double w2 = Run(Req("MG1", Poi(3), Gen(2, 16))).Metrics!.Wq!.Value;
    Check("variance order M/D/1 < M/M/1 < M/G/1(σ²=16)", w0 < w1 && w1 < w2, $"{w0} {w1} {w2}");
    // More servers at the same load per server → shorter wait
    double prev = double.MaxValue; bool mono = true;
    for (int c = 1; c <= 10; c++)
    {
        double wq = Run(Req("MMC", Poi(2.0 / (0.8 * c)), Exp(2), c)).Metrics!.Wq!.Value;
        mono &= wq < prev; prev = wq;
    }
    Check("M/M/c Wq falls as c grows at ρ=0.8", mono);
    double g0 = Run(Req("GGC", Det(1), Exp(2.4), 3)).Metrics!.Wq!.Value;   // D/M/3
    double g1 = Run(Req("GGC", Poi(1), Exp(2.4), 3)).Metrics!.Wq!.Value;   // M/M/3
    double g2 = Run(Req("GGC", Gen(1, 4), Exp(2.4), 3)).Metrics!.Wq!.Value; // bursty arrivals
    Check("G/G/3 arrival variance order D < M < bursty", g0 < g1 && g1 < g2, $"{g0} {g1} {g2}");
}

// =====================================================================================
Section("5. Input units (hour / minute / second, rate vs mean)");
// -------------------------------------------------------------------------------------
{
    // the same queue entered six ways: λ = 20/hr, μ = 30/hr
    var ways = new (string, object, object)[]
    {
        ("mean minutes", Poi(3), Exp(2)),
        ("mean hours", Poi(0.05, "meanHours"), Exp(2.0 / 60, "meanHours")),
        ("mean seconds", Poi(180, "meanSeconds"), Exp(120, "meanSeconds")),
        ("rate per hour", Poi(20, "ratePerHour"), Exp(30, "ratePerHour")),
        ("rate per minute", Poi(1.0 / 3, "ratePerMinute"), Exp(0.5, "ratePerMinute")),
        ("rate per second", Poi(1.0 / 180, "ratePerSecond"), Exp(1.0 / 120, "ratePerSecond")),
    };
    foreach (var (n, a, s) in ways)
    {
        var m = Run(Req("MM1", a, s, 1, "hour")).Metrics!;
        Near(n + " λ=20/hr", m.Lambda, 20); Near(n + " μ=30/hr", m.Mu, 30); Near(n + " W=0.1hr", m.W, 0.1);
    }
    // gamma θ, uniform, general, deterministic, normal in different units
    Near("gamma θ in hours", Run(Req("MG1", Poi(3), Gam(2, 1.0 / 60, "hour"))).Metrics!.Mu, 0.5);
    Near("gamma θ in seconds", Run(Req("MG1", Poi(3), Gam(2, 60, "second"))).Metrics!.Mu, 0.5);
    Near("uniform in seconds", Run(Req("MG1", Poi(3), Uni(60, 180, "second"))).Metrics!.Mu, 0.5);
    Near("uniform var in seconds→min²", Run(Req("MG1", Poi(3), Uni(60, 180, "second"))).Metrics!.Lq, 13.0 / 18);
    Near("general var hr²→min²", Run(Req("MG1", Poi(3), Gen(2.0 / 60, 1.0 / 3600 / 3, "hour"))).Metrics!.Lq, 13.0 / 18);
    Near("deterministic", Run(Req("MG1", Poi(3), Det(2))).Metrics!.Lq, 2.0 / 3);
    Near("normal sd=0", Run(Req("MG1", Poi(3), Nor(2, 0))).Metrics!.Lq, 2.0 / 3);
    // output unit only rescales: L same, W scales by 60 / 3600
    var h = Run(Req("MGC", Poi(1), Gam(2, 0.75), 2, "hour")).Metrics!;
    var mi = Run(Req("MGC", Poi(1), Gam(2, 0.75), 2, "minute")).Metrics!;
    var se = Run(Req("MGC", Poi(1), Gam(2, 0.75), 2, "second")).Metrics!;
    Near("L same in all units", h.L, mi.L!.Value); Near("L same s", se.L, mi.L!.Value);
    Near("W min = 60·W hr", mi.W, 60 * h.W!.Value); Near("W s = 60·W min", se.W, 60 * mi.W!.Value);
    Near("λ hr = 60·λ min", h.Lambda, 60 * mi.Lambda);
}

// =====================================================================================
Section("6. Stability: ρ ≥ 1 must be rejected, ρ < 1 accepted");
// -------------------------------------------------------------------------------------
{
    void Unstable(string n, JsonElement j, double rho)
    {
        var r = Run(j);
        Check(n + " Ok=false", !r.Ok);
        Check(n + " error text", r.Error?.Contains("unstable") == true, r.Error ?? "");
        Near(n + " ρ reported", r.Metrics?.Rho, rho, 1e-9);
        Check(n + " no Lq/Wq/L/W/P0", r.Metrics is { Lq: null, Wq: null, L: null, W: null, P0: null });
        Check(n + " λ, μ still given (for suggestions)", r.Metrics is { Lambda: > 0, Mu: > 0 });
    }
    // exactly 1, for every model
    Unstable("MM1 ρ=1", Req("MM1", Poi(2), Exp(2)), 1);
    Unstable("MMC ρ=1 c=3", Req("MMC", Poi(1), Exp(3), 3), 1);
    Unstable("MG1 ρ=1", Req("MG1", Poi(2), Uni(1, 3)), 1);
    Unstable("MGC ρ=1 c=4", Req("MGC", Poi(1), Gam(2, 2), 4), 1);
    Unstable("GG1 ρ=1", Req("GG1", Uni(1, 3), Gen(2, 1)), 1);
    Unstable("GGC ρ=1 c=5", Req("GGC", Uni(0.5, 1.5), Gen(5, 2), 5), 1);
    Unstable("GGC ρ=1 c=50", Req("GGC", Gen(1, 0.3), Gam(5, 10), 50), 1);
    // above 1
    Unstable("MM1 ρ=1.5", Req("MM1", Poi(2), Exp(3)), 1.5);
    Unstable("MMC ρ=2 c=2", Req("MMC", Poi(1), Exp(4), 2), 2);
    Unstable("MG1 ρ=10", Req("MG1", Poi(1), Det(10)), 10);
    Unstable("MGC ρ=1.25 c=2", Req("MGC", Poi(1), Uni(2, 3), 2), 1.25);
    Unstable("GGC ρ=1.5 c=2", Req("GGC", Gam(2, 0.5), Uni(2, 4), 2), 1.5);
    Unstable("GG1 ρ=1.0001", Req("GG1", Gen(1, 1), Gen(1.0001, 1)), 1.0001);
    // ρ exactly 1 reached through unit conversion (float rounding must not slip under 1)
    Unstable("ρ=1 0.1 hr vs 6 min", Req("MM1", Poi(0.1, "meanHours"), Exp(6)), 1);
    Unstable("ρ=1 360 s vs 6 min", Req("MM1", Poi(360, "meanSeconds"), Exp(6)), 1);
    Unstable("ρ=1 1/3 hr vs 20 min", Req("MM1", Poi(1.0 / 3, "meanHours"), Exp(20)), 1);
    Unstable("ρ=1 rate 7/hr vs 7/hr", Req("MM1", Poi(7, "ratePerHour"), Exp(7, "ratePerHour")), 1);
    Unstable("ρ=1 θ in sec", Req("MG1", Poi(1), Gam(3, 20, "second")), 1);
    Unstable("ρ=1 0.54 min vs 0.009 hr (regression)", Req("MM1", Poi(0.54), Exp(0.009, "meanHours")), 1);
    Unstable("ρ=1 0.009 hr vs 0.54 min (regression)", Req("MM1", Poi(0.009, "meanHours"), Exp(0.54)), 1);
    Unstable("ρ=1 uniform sec", Req("MG1", Poi(2), Uni(60, 180, "second")), 1);
    int slipped = 0;
    for (int n = 1; n <= 3600; n++) // λ = μ = n per hour, entered as mean seconds vs mean minutes
    {
        var r = Run(Req("MMC", Poi(3600.0 / n, "meanSeconds"), Exp(60.0 / n), 1));
        if (r.Ok) slipped++;
    }
    Check("ρ=1 never slips under 1 via unit rounding (3600 cases)", slipped == 0, $"{slipped} slipped");
    int typed = 0;
    for (int i = 1; i <= 20000; i++) // hours typed with 3 decimals vs the same time typed in minutes
    {
        double hr = i / 1000.0, min = (double)(i * 60m / 1000m);
        if (Run(Req("MM1", Poi(min), Exp(hr, "meanHours"))).Ok) typed++;
        if (Run(Req("MM1", Poi(hr, "meanHours"), Exp(min))).Ok) typed++;
    }
    Check("ρ=1 typed hr vs min (40000 cases)", typed == 0, $"{typed} slipped");
    // c×μ = λ exactly for c = 1..50
    int cSlip = 0;
    for (int c = 1; c <= 50; c++) if (Run(Req("MMC", Poi(1.0 / c), Exp(1), c)).Ok) cSlip++;
    Check("MMC λ=cμ rejected for c=1..50", cSlip == 0, $"{cSlip} slipped");

    // just below 1: must be accepted and give huge but finite numbers
    foreach (var (n, j) in new (string, JsonElement)[]
    {
        ("MM1 ρ=0.9999", Req("MM1", Poi(1), Exp(0.9999))),
        ("MMC ρ=0.9999 c=50", Req("MMC", Poi(1), Exp(49.995), 50)),
        ("MG1 ρ=0.9999", Req("MG1", Poi(1), Uni(0.5, 1.4998))),
        ("MGC ρ=0.9999 c=10", Req("MGC", Poi(1), Gen(9.999, 5), 10)),
        ("GG1 ρ=0.9999", Req("GG1", Gen(1, 0.5), Gen(0.9999, 0.5))),
        ("GGC ρ=0.9999 c=20", Req("GGC", Uni(0.5, 1.5), Gen(19.998, 3), 20)),
    })
    {
        var r = Run(j);
        Check(n + " accepted", r.Ok, r.Error ?? "");
        Check(n + " finite & positive", r.Metrics is { L: > 0, W: > 0 } m && double.IsFinite(m.L!.Value), $"{r.Metrics?.L}");
    }
    Near("MM1 ρ=0.9999 L=9999", Run(Req("MM1", Poi(1), Exp(0.9999))).Metrics!.L, 9999, 1e-6);

    // UI suggestions (formulas from Home.razor): applying any of them must make the queue stable
    var rnd = new Random(5);
    int sugBad = 0;
    for (int t = 0; t < 2000; t++)
    {
        int c = 1 + rnd.Next(10);
        double ms = 1 + rnd.NextDouble() * 10, rho = 1 + rnd.NextDouble() * 5;
        if (t % 10 == 0) rho = Math.Round(rho);                   // integer λ/μ ratios too
        double ma = ms / (rho * c);
        var r = Run(Req("MMC", Poi(ma), Exp(ms), c));
        if (r.Ok) { sugBad++; continue; }
        var m = r.Metrics!;
        int cNew = (int)Math.Floor(m.Lambda / m.Mu + QueueCalculator.Epsilon) + 1; // "Add more servers: c ≥ ⌊λ/μ⌋+1"
        if (cNew <= QueueCalculator.MaxServers && !Run(Req("MMC", Poi(ma), Exp(ms), cNew)).Ok) sugBad++;
        double sMax = c / m.Lambda;                               // "mean service time < c/λ"
        if (!Run(Req("MMC", Poi(ma), Exp(sMax * 0.9999), c)).Ok) sugBad++;
        if (Run(Req("MMC", Poi(ma), Exp(sMax), c)).Ok) sugBad++;    // the limit itself is still ρ = 1
        double aMin = 1 / (c * m.Mu);                             // "mean inter-arrival time > 1/(c·μ)"
        if (!Run(Req("MMC", Poi(aMin * 1.0001), Exp(ms), c)).Ok) sugBad++;
        if (Run(Req("MMC", Poi(aMin), Exp(ms), c)).Ok) sugBad++;
    }
    Check("all 3 suggestions stabilise the queue (2000 unstable cases)", sugBad == 0, $"{sugBad} bad");

    // The user's example: M/M/1, arrival 0.1 hr, service 2.1 hr → ρ = 21
    var ex = Run(Req("MM1", Poi(0.1, "meanHours"), Exp(2.1, "meanHours"), 1, "hour")).Metrics!;
    Near("example: service time limit = 0.1 hr", 1 / ex.Lambda, 0.1);
    Near("example: arrival time limit = 2.1 hr", 1 / ex.Mu, 2.1);
    Check("example: c ≥ 22", (int)Math.Floor(ex.Lambda / ex.Mu + QueueCalculator.Epsilon) + 1 == 22);
    Check("example: service 0.09 hr, 1 server → stable", Run(Req("MM1", Poi(0.1, "meanHours"), Exp(0.09, "meanHours"))).Ok);
    Check("example: service 2.1 hr, 22 servers → stable", Run(Req("MMC", Poi(0.1, "meanHours"), Exp(2.1, "meanHours"), 22)).Ok);
    Check("example: service 2.1 hr, 21 servers → still unstable", !Run(Req("MMC", Poi(0.1, "meanHours"), Exp(2.1, "meanHours"), 21)).Ok);
    Check("example: arrival 2.2 hr, 1 server → stable", Run(Req("MM1", Poi(2.2, "meanHours"), Exp(2.1, "meanHours"))).Ok);
    Check("example: service 11 hr (rate typed as time), 22 servers → unstable ρ=5",
          Run(Req("MMC", Poi(0.1, "meanHours"), Exp(11, "meanHours"), 22)) is { Ok: false, Metrics.Rho: var r5 } && Math.Abs(r5 - 5) < 1e-9);
}

// =====================================================================================
Section("7. Invalid input is rejected with a message (API / calculator)");
// -------------------------------------------------------------------------------------
{
    void Rejects(string n, Func<JsonElement> make, string contains)
    {
        string? e;
        try { e = ErrorOf(make()); } catch (Exception ex) { e = "CRASH " + ex.GetType().Name; }
        Check(n, e is not null && !e.StartsWith("UNSTABLE") && !e.StartsWith("CRASH") && e.Contains(contains), e ?? "(accepted)");
    }
    JsonElement Raw(string s) => JsonDocument.Parse(s).RootElement;

    Rejects("mean 0", () => Req("MM1", Poi(0), Exp(2)), "greater than 0");
    Rejects("negative mean", () => Req("MM1", Poi(3), Exp(-2)), "greater than 0");
    Rejects("rate 0", () => Req("MM1", Poi(0, "ratePerHour"), Exp(2)), "greater than 0");
    Rejects("gamma k=0", () => Req("MG1", Poi(3), Gam(0, 1)), "greater than 0");
    Rejects("gamma θ<0", () => Req("MG1", Poi(3), Gam(1, -1)), "greater than 0");
    Rejects("uniform max=min", () => Req("MG1", Poi(3), Uni(2, 2)), "max must be greater");
    Rejects("uniform max<min", () => Req("MG1", Poi(3), Uni(3, 1)), "max must be greater");
    Rejects("general var<0", () => Req("MG1", Poi(3), Gen(2, -1)), "0 or more");
    Rejects("normal sd<0", () => Req("MG1", Poi(3), Nor(2, -1)), "0 or more");
    Rejects("servers 0", () => Req("MMC", Poi(3), Exp(2), 0), "servers");
    Rejects("servers 51", () => Req("MMC", Poi(3), Exp(2), 51), "servers");
    Rejects("servers 2.5", () => Raw("""{"model":"MMC","outputUnit":"hour","servers":2.5,"arrival":{"dist":"poisson","params":{"mode":"meanMinutes","value":3}},"service":{"dist":"exponential","params":{"mode":"meanMinutes","value":2}}}"""), "servers");
    Rejects("servers missing", () => Raw("""{"model":"MGC","outputUnit":"hour","arrival":{"dist":"poisson","params":{"mode":"meanMinutes","value":3}},"service":{"dist":"exponential","params":{"mode":"meanMinutes","value":2}}}"""), "servers");
    Rejects("value is text", () => Raw("""{"model":"MM1","outputUnit":"hour","arrival":{"dist":"poisson","params":{"mode":"meanMinutes","value":"3"}},"service":{"dist":"exponential","params":{"mode":"meanMinutes","value":2}}}"""), "must be a number");
    Rejects("gamma arrival in M/M/1", () => Req("MM1", Gam(1, 3), Exp(2)), "not allowed");
    Rejects("uniform service in M/M/c", () => Req("MMC", Poi(3), Uni(1, 3), 2), "not allowed");
    Rejects("uniform arrival in M/G/1", () => Req("MG1", Uni(1, 3), Exp(2)), "not allowed");
    Rejects("unknown model GGX", () => Req("GGX", Poi(3), Exp(2), 2), "model must be");
    Rejects("GGC servers missing", () => Raw("""{"model":"GGC","outputUnit":"hour","arrival":{"dist":"poisson","params":{"mode":"meanMinutes","value":3}},"service":{"dist":"exponential","params":{"mode":"meanMinutes","value":2}}}"""), "servers");
    Rejects("GGC servers 51", () => Req("GGC", Uni(1, 3), Exp(2), 51), "servers");
    Rejects("bad output unit", () => Req("MM1", Poi(3), Exp(2), 1, "day"), "outputUnit");
    Rejects("bad mode", () => Req("MM1", Poi(3, "perDay"), Exp(2)), "mode must be");
    Rejects("bad unit", () => Req("MG1", Poi(3), Uni(1, 3, "day")), "must be \"hour\"");
    Rejects("missing arrival", () => Raw("""{"model":"MM1","outputUnit":"hour","service":{"dist":"exponential","params":{"mode":"meanMinutes","value":2}}}"""), "Missing field: arrival");
    Rejects("not an object", () => Raw("[1,2]"), "JSON object");
}

// =====================================================================================
Section("8. UI form (QueueForm.Build) – what the page sends / the messages it shows");
// -------------------------------------------------------------------------------------
{
    QueueForm F(string model, Action<QueueForm> set) { var f = new QueueForm(); f.ChangeModel(model); set(f); return f; }
    void UiErr(string n, QueueForm f, string contains)
    {
        var (req, err) = f.Build();
        Check(n, req is null && err?.Contains(contains) == true, err ?? "(accepted)");
    }
    Result UiRun(QueueForm f) { var (req, err) = f.Build(); if (err != null) throw new Exception(err); return Run(req!.Value); }

    UiErr("empty arrival", F("MM1", f => f.Service.Value = "2"), "Arrival time: the value");
    UiErr("text 'abc'", F("MM1", f => { f.Arrival.Value = "abc"; f.Service.Value = "2"; }), "Arrival");
    UiErr("zero service", F("MM1", f => { f.Arrival.Value = "3"; f.Service.Value = "0"; }), "Service time: the value");
    UiErr("negative", F("MM1", f => { f.Arrival.Value = "-3"; f.Service.Value = "2"; }), "greater than 0");
    UiErr("NaN", F("MM1", f => { f.Arrival.Value = "NaN"; f.Service.Value = "2"; }), "Arrival");
    UiErr("Infinity", F("MM1", f => { f.Arrival.Value = "Infinity"; f.Service.Value = "2"; }), "Arrival");
    UiErr("servers 0", F("MMC", f => { f.Servers = "0"; f.Arrival.Value = "3"; f.Service.Value = "2"; }), "Number of servers");
    UiErr("servers 1.5", F("MMC", f => { f.Servers = "1.5"; f.Arrival.Value = "3"; f.Service.Value = "2"; }), "Number of servers");
    UiErr("servers 51", F("MMC", f => { f.Servers = "51"; f.Arrival.Value = "3"; f.Service.Value = "2"; }), "Number of servers");
    UiErr("uniform max<min", F("MG1", f => { f.Arrival.Value = "3"; f.Service.Dist = "uniform"; f.Service.Min = "3"; f.Service.Max = "1"; }), "max must be greater");
    UiErr("gamma k empty", F("MG1", f => { f.Arrival.Value = "3"; f.Service.Dist = "gamma"; f.Service.Theta = "1"; }), "shape k");
    UiErr("general var -1", F("GG1", f => { f.Arrival.Value = "3"; f.Service.Dist = "general"; f.Service.Mean = "2"; f.Service.Var = "-1"; }), "variance");

    // UI defaults: input is "mean time" with unit hours (DistState.Unit = "hour")
    var r = UiRun(F("MM1", f => { f.Arrival.Value = "3"; f.Service.Value = "2"; f.Arrival.Unit = "minute"; f.Service.Unit = "minute"; }));
    Near("UI MM1 3 min / 2 min → W=0.1 hr", r.Metrics!.W, 0.1);
    var r2 = UiRun(F("MM1", f => { f.Arrival.Value = "3"; f.Service.Value = "2"; }));
    Near("UI default unit is hours: 3 hr / 2 hr → λ=1/3 per hr", r2.Metrics!.Lambda, 1.0 / 3);
    var r3 = UiRun(F("MMC", f => { f.Servers = "3"; f.Arrival.Value = "6"; f.Service.Value = "15"; f.Arrival.Unit = "minute"; f.Service.Unit = "minute"; }));
    Near("UI MMC textbook L", r3.Metrics!.L, 6.011235955, 1e-6);
    var r4 = UiRun(F("MM1", f => { f.Arrival.Value = "2"; f.Service.Value = "3"; }));
    Check("UI ρ>1 returns unstable result (not exception)", !r4.Ok && r4.Metrics!.Rho > 1);
    var r5 = UiRun(F("GG1", f => { f.Arrival.Dist = "uniform"; f.Arrival.Min = "2"; f.Arrival.Max = "6"; f.Service.Dist = "gamma"; f.Service.K = "4"; f.Service.Theta = "0.75"; f.Arrival.Unit = "minute"; f.Service.Unit = "minute"; f.OutputUnit = "minute"; }));
    Near("UI GG1 textbook Wq", r5.Metrics!.Wq, 1.5);
    var r6 = UiRun(F("GGC", f => { f.Servers = "2"; f.Arrival.Dist = "uniform"; f.Arrival.Min = "0.5"; f.Arrival.Max = "1.5"; f.Service.Dist = "gamma"; f.Service.K = "2"; f.Service.Theta = "0.75"; f.Arrival.Unit = "minute"; f.Service.Unit = "minute"; f.OutputUnit = "minute"; }));
    Near("UI GGC textbook Wq", r6.Metrics!.Wq, 0.5625);
    Check("UI GGC shows servers field (Multi)", F("GGC", _ => { }).Multi);
    Check("UI model list has 6 models incl. G/G/c", QueueForm.Models.Length == 6 && QueueForm.Models.Any(x => x.Value == "GGC"));
    UiErr("GGC servers 0", F("GGC", f => { f.Servers = "0"; f.Arrival.Value = "3"; f.Service.Value = "2"; }), "Number of servers");

    // switching model resets distributions to allowed ones
    var sw = new QueueForm(); sw.ChangeModel("GG1"); sw.Arrival.Dist = "uniform"; sw.Service.Dist = "gamma"; sw.ChangeModel("MM1");
    Check("switch GG1→MM1 resets to poisson/exponential", sw.Arrival.Dist == "poisson" && sw.Service.Dist == "exponential");
    sw.ChangeModel("MG1"); Check("MG1 starts with exponential service", sw.Service.Dist == "exponential");

    // the unit box keeps the user's choice when the distribution or model changes
    var uf = new QueueForm(); uf.ChangeModel("GG1");
    Check("default unit is hour", uf.Arrival.Unit == "hour" && uf.Service.Unit == "hour");
    uf.Arrival.Unit = "second"; uf.Service.Unit = "minute";
    bool kept = true;
    foreach (var d in new[] { "gamma", "uniform", "general", "poisson" }) { uf.Arrival.Dist = d; kept &= uf.Arrival.Unit == "second"; }
    foreach (var d in new[] { "gamma", "uniform", "general", "exponential" }) { uf.Service.Dist = d; kept &= uf.Service.Unit == "minute"; }
    uf.ChangeModel("MGC"); uf.ChangeModel("MM1");
    Check("unit kept across distribution and model changes", kept && uf.Arrival.Unit == "second" && uf.Service.Unit == "minute");
    // and the chosen unit is what gets sent, for every distribution
    var ug = UiRun(F("GG1", f => { f.Arrival.Dist = "gamma"; f.Arrival.K = "1"; f.Arrival.Theta = "180"; f.Arrival.Unit = "second";
                                  f.Service.Dist = "uniform"; f.Service.Min = "1"; f.Service.Max = "3"; f.Service.Unit = "minute"; f.OutputUnit = "minute"; }));
    Near("gamma θ in sec + uniform in min sent with the box unit", ug.Metrics!.Lambda, 1.0 / 3);

    // Simulator boxes: time typed in the box unit is converted to the simulation unit
    Near("sim: 0.1 hr → 6 min", Ui.ConvertTime(0.1, "hour", "minute"), 6);
    Near("sim: 90 sec → 1.5 min", Ui.ConvertTime(90, "second", "minute"), 1.5);
    Near("sim: 2 min → 120 sec", Ui.ConvertTime(2, "minute", "second"), 120);
    Near("sim: 30 min → 0.5 hr", Ui.ConvertTime(30, "minute", "hour"), 0.5);
    Near("sim: same unit unchanged", Ui.ConvertTime(1.3, "minute", "minute"), 1.3);
    var ss = new SimState(); ss.Arrival.Unit = "minute"; ss.Service.Unit = "second"; ss.Unit = "second"; ss.Reset();
    Check("sim: default box unit = hour (= default time unit) and Reset restores it",
          ss.Arrival.Unit == "hour" && ss.Service.Unit == "hour" && ss.Unit == "hour");
    var fresh = new SimState();
    Check("sim: input boxes start empty", fresh.Arrival.Value == "" && fresh.Service.Value == "" && fresh.Servers == ""
          && fresh.Arrival.P1 == "" && fresh.Service.P2 == "" && fresh.Customers == "");
    var used = new SimState(); used.Arrival.Value = "1.3"; used.Service.Value = "2.3"; used.Servers = "3"; used.Reset();
    Check("sim: Reset empties the input boxes", used.Arrival.Value == "" && used.Service.Value == "" && used.Servers == "");

    // display formatting of utilisation
    Check("Ui.Pct(0.75) = 75.00%", Ui.Pct(0.75) == "75.00%");
    Check("Ui.Pct(1.5) = 150.00%", Ui.Pct(1.5) == "150.00%");
    Check("Ui.Num(null) = –", Ui.Num(null) == "–");
}

sections.Add((current, secPass, secFail));
Console.WriteLine("\n================ SUMMARY ================");
foreach (var (n, p, f) in sections) Console.WriteLine($"{(f == 0 ? "PASS" : "FAIL"),-5} {p,7} passed {f,5} failed   {n}");
Console.WriteLine($"TOTAL {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
