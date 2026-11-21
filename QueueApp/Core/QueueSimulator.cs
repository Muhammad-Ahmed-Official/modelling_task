// Stochastic (discrete-event) simulation of a FCFS queue with c identical servers (ATMs).
//
// M arrivals: a Poisson CDF lookup table is built for λ (k = 0, 1, 2 … until the cumulative
//             probability reaches 0.99999). One customer is simulated per row of that table.
//             Each inter-arrival time is the k whose [lookup, cumulative) interval holds a
//             uniform random number. The first customer arrives at time 0.
// G arrivals: inter-arrival times are drawn from the chosen distribution (Uniform, Normal,
//             Gamma, Deterministic) for the requested number of customers.
// Service:    Exponential (M) or the chosen general distribution (G).
//
// All times are in the simulation time unit (the unit chosen on the page).

namespace QueueApp.Core;

/// One row of the Poisson CDF lookup table.
/// Lookup = lower end of the random-number interval (previous cumulative + 0.00001, 0 for k = 0).
public record PoissonRow(int K, double P, double Cum, double Lookup);

/// One simulated customer (times in the simulation unit).
/// IdleFrom = when the chosen server became free; the server is idle from IdleFrom to Start.
public record SimCustomer(int Id, PoissonRow? Row, double Random, double InterArrival, double Arrival,
    double Service, double Start, double End, int Server, double IdleFrom)
{
    public double Wait => Start - Arrival;        // time in queue
    public double Response => Start - Arrival;    // arrival -> first service (FCFS, non-preemptive)
    public double Turnaround => End - Arrival;    // time in system
}

/// Simulated performance measures.
public record SimMeasures(
    double AvgInterArrival, double AvgService, double AvgWait, double AvgResponse, double AvgTurnaround,
    double Lq, double L, double Utilization, double[] ServerUtilization,
    int Waited, double MaxWait, int MaxQueue, double TotalTime);

/// Validated simulator input. Model: MM1, MMC, MG1, MGC, GG1, GGC.
/// For M arrivals, Lambda is the Poisson lookup parameter and Arrival is null.
public record SimInput(string Model, int Servers, string Unit, double? Lambda, DistSpec? Arrival,
    DistSpec Service, int Customers, int Seed, bool Round);

public record SimResult(
    SimInput Input, string ModelName,
    List<PoissonRow> Table, List<SimCustomer> Customers, SimMeasures Sim,
    double TheoryRho, Metrics? Theory, string? TheoryMethod, string? TheoryNote);

public static class QueueSimulator
{
    public const int MaxCustomers = 1000;
    public const int MaxLookupCustomers = 10;
    public const int MaxTableRows = 1000;
    public const double MaxLambda = 200;
    public const double CumTarget = 0.99999;

    public static bool MarkovArrivals(string model) => model is "MM1" or "MMC" or "MG1" or "MGC";
    public static bool MarkovService(string model) => model is "MM1" or "MMC";
    public static bool Multi(string model) => model is "MMC" or "MGC" or "GGC";

    public static SimResult Run(SimInput inp)
    {
        int c = Multi(inp.Model) ? inp.Servers : 1;
        var rng = new Random(inp.Seed);

        // ---- Poisson CDF lookup table (M arrivals) ----
        var table = inp.Lambda is { } lam ? PoissonTable(lam) : [];
        // one customer per table row, at most MaxLookupCustomers
        int n = inp.Lambda is null ? inp.Customers : Math.Min(table.Count, MaxLookupCustomers);

        // ---- event-by-event simulation ----
        var freeAt = new double[c];
        var list = new List<SimCustomer>(n);
        double clock = 0;
        for (int i = 0; i < n; i++)
        {
            double rn = rng.NextDouble();
            double ia;
            if (i == 0) ia = 0; // first customer arrives at time 0
            else if (inp.Lambda is not null) ia = Lookup(table, rn);
            else
            {
                ia = Sample(inp.Arrival!, rng);
                if (inp.Round) ia = Math.Round(ia, MidpointRounding.AwayFromZero);
            }

            double sv = Sample(inp.Service, rng);
            if (inp.Round) sv = Math.Max(1, Math.Round(sv, MidpointRounding.AwayFromZero));

            clock += ia;

            // FCFS: lowest-numbered idle server, otherwise the one that frees up first
            int s = -1;
            for (int k = 0; k < c; k++) if (freeAt[k] <= clock + 1e-12) { s = k; break; }
            if (s < 0) { s = 0; for (int k = 1; k < c; k++) if (freeAt[k] < freeAt[s]) s = k; }

            double start = Math.Max(clock, freeAt[s]);
            double end = start + sv;
            list.Add(new SimCustomer(i + 1, i < table.Count ? table[i] : null, i == 0 ? double.NaN : rn,
                ia, clock, sv, start, end, s + 1, freeAt[s]));
            freeAt[s] = end;
        }

        var sim = Measure(list, c);

        // ---- theory to compare with (same means/variances the simulation draws from) ----
        double meanA = inp.Lambda ?? inp.Arrival!.Mean;
        double varA = inp.Lambda is { } l2 ? l2 * l2 : inp.Arrival!.Var;
        double theoryRho = (1 / meanA) / (c / inp.Service.Mean);
        Metrics? theory = null;
        string? method = null, note = null;
        if (inp.Model == "GGC")
        {
            note = $"No closed-form result for G/G/{c} — simulation is the answer!";
        }
        else
        {
            var arrival = new DistSpec(DistKind.Exponential, meanA, varA);
            if (inp.Arrival is not null) arrival = inp.Arrival;
            // unit 2 = minutes -> conversion factor 1, so values stay in the simulation unit
            var r = QueueCalculator.Calculate(new ParsedInput(inp.Model, 2, arrival, inp.Service, c));
            if (r.Ok) { theory = r.Metrics; method = r.Method; }
            else note = $"ρ = {QueueCalculator.Fmt(theoryRho)} ≥ 1 — the queue is UNSTABLE in theory. " +
                        "The queue keeps growing; longer runs give longer waits.";
        }

        return new SimResult(inp, QueueCalculator.ModelName(inp.Model, c), table, list, sim,
            theoryRho, theory, method, note);
    }

    // ---------- Poisson CDF lookup ----------
    // P(X = k) = e^(-λ)·λ^k / k!   (computed iteratively: P(k) = P(k-1)·λ/k)
    public static List<PoissonRow> PoissonTable(double lam)
    {
        var rows = new List<PoissonRow>();
        double p = Math.Exp(-lam), cum = 0;
        for (int k = 0; k < MaxTableRows; k++)
        {
            if (k > 0) p *= lam / k;
            double lookup = k == 0 ? 0 : cum + 0.00001;
            cum += p;
            rows.Add(new PoissonRow(k, p, cum, lookup));
            if (cum >= CumTarget) break;
        }
        return rows;
    }

    // inter-arrival = k such that lookup(k) <= rn < cumulative(k)
    static int Lookup(List<PoissonRow> table, double rn)
    {
        foreach (var r in table) if (rn < r.Cum) return r.K;
        return table[^1].K;
    }

    // ---------- measures ----------
    static SimMeasures Measure(List<SimCustomer> c, int servers)
    {
        int n = c.Count;
        double T = c.Max(x => x.End);
        if (T <= 0) T = 1e-9;
        double sIa = 0, sSv = 0, sW = 0, sR = 0, sTa = 0, maxW = 0;
        int waited = 0;
        var busy = new double[servers];
        foreach (var x in c)
        {
            sIa += x.InterArrival; sSv += x.Service; sW += x.Wait; sR += x.Response; sTa += x.Turnaround;
            busy[x.Server - 1] += x.Service;
            if (x.Wait > 1e-9) waited++;
            maxW = Math.Max(maxW, x.Wait);
        }

        // longest waiting line: +1 when a waiting customer arrives, -1 when they start service
        var ev = new List<(double T, int D)>();
        foreach (var x in c)
            if (x.Wait > 1e-9) { ev.Add((x.Arrival, +1)); ev.Add((x.Start, -1)); }
        ev.Sort((a, b) => a.T != b.T ? a.T.CompareTo(b.T) : a.D.CompareTo(b.D));
        int q = 0, maxQ = 0;
        foreach (var e in ev) { q += e.D; maxQ = Math.Max(maxQ, q); }

        return new SimMeasures(
            AvgInterArrival: sIa / n, AvgService: sSv / n, AvgWait: sW / n, AvgResponse: sR / n,
            AvgTurnaround: sTa / n, Lq: sW / T, L: sTa / T, Utilization: sSv / (servers * T),
            ServerUtilization: busy.Select(b => b / T).ToArray(),
            Waited: waited, MaxWait: maxW, MaxQueue: maxQ, TotalTime: T);
    }

    // ---------- random variates ----------
    public static double Sample(DistSpec d, Random r) => d.Kind switch
    {
        DistKind.Exponential => -d.Mean * Math.Log(1.0 - r.NextDouble()),
        DistKind.Gamma => Gamma(d.K, r) * d.Theta,
        // General (mean, variance) -> gamma with shape mean²/var and scale var/mean
        DistKind.General => d.Var <= 0 ? d.Mean : Gamma(d.Mean * d.Mean / d.Var, r) * (d.Var / d.Mean),
        DistKind.Normal => TruncNormal(d.Mean, Math.Sqrt(d.Var), r),
        DistKind.Deterministic => d.Mean,
        _ => d.Min + (d.Max - d.Min) * r.NextDouble(),
    };

    // Normal re-drawn while ≤ 0 (times cannot be negative)
    static double TruncNormal(double mean, double sd, Random r)
    {
        for (int i = 0; i < 100; i++)
        {
            double x = mean + sd * Normal(r);
            if (x > 0) return x;
        }
        return 1e-9;
    }

    // Marsaglia–Tsang; for k < 1 use the boost Gamma(k) = Gamma(k+1)·U^(1/k)
    static double Gamma(double k, Random r)
    {
        if (k < 1) return Gamma(k + 1, r) * Math.Pow(1.0 - r.NextDouble(), 1.0 / k);
        double d = k - 1.0 / 3.0, c = 1.0 / Math.Sqrt(9.0 * d);
        while (true)
        {
            double x, v;
            do { x = Normal(r); v = 1 + c * x; } while (v <= 0);
            v = v * v * v;
            double u = 1.0 - r.NextDouble();
            if (Math.Log(u) < 0.5 * x * x + d - d * v + d * Math.Log(v)) return d * v;
        }
    }

    // Box–Muller
    static double Normal(Random r)
    {
        double u1 = 1.0 - r.NextDouble(), u2 = r.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
