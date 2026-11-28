// Stochastic (discrete-event) simulation of a FCFS queue with c identical servers.
//
// M arrivals: a Poisson CDF lookup table is built for λ (k = 0, 1, 2 … until the cumulative
//             probability reaches 0.99999). One customer is simulated per row of that table.
//             Each inter-arrival time is the k whose [lookup, cumulative) interval holds a
//             uniform random number. The first customer arrives at time 0.
// G arrivals: inter-arrival times are drawn from the chosen distribution for the requested
//             number of customers.
// Service:    Exponential (M) or the chosen general distribution (G).
//
// Random variates (RN = uniform random number in (0, 1]):
//   Exponential  X = −μ·ln(RN)                         (μ = mean time)
//   Uniform      X = a + (b − a)·RN
//   Normal       Z = √(−2·ln RN₁)·cos(2π·RN₂),  X = μ + σ·Z   (re-drawn while X ≤ 0)
//   Gamma        X = −(1/β)·ln(RN₁·RN₂·…·RNₖ)        (β = 1/θ, k a whole number)
//   Mean & var   drawn as a Normal with that mean and σ = √variance
//
// Priority (optional): each customer gets priority = (int)(3·R) + 1, i.e. 1, 2 or 3 (1 = highest).
//             A free server takes the waiting customer with the smallest priority number, ties
//             by arrival time. Non-preemptive: a customer in service is never interrupted.
//             Without priority the queue is FCFS.
//
// All times are in the simulation time unit (the unit chosen on the page).

namespace QueueApp.Core;

/// One row of the Poisson CDF lookup table.
/// Lookup = lower end of the random-number interval (previous cumulative + 0.00001, 0 for k = 0).
public record PoissonRow(int K, double P, double Cum, double Lookup);

/// One simulated customer (times in the simulation unit).
/// IdleFrom = when the chosen server became free; the server is idle from IdleFrom to Start.
public record SimCustomer(int Id, PoissonRow? Row, double Random, double InterArrival, double Arrival,
    double Service, double Start, double End, int Server, double IdleFrom,
    double[] ArrivalRns, double[] ServiceRns, double PriorityRn = double.NaN, int Priority = 0)
{
    public double Wait => Start - Arrival;        // time in queue
    public double Response => Start - Arrival;    // arrival -> first service (non-preemptive)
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
    DistSpec Service, int Customers, int Seed, bool Round, bool Priority = false);

public record SimResult(
    SimInput Input, string ModelName,
    List<PoissonRow> Table, List<SimCustomer> Customers, SimMeasures Sim,
    double TheoryRho, Metrics? Theory, string? TheoryMethod, string? TheoryNote);

public static class QueueSimulator
{
    public const int MaxCustomers = 1000;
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
        // one customer per table row (the table stops once the cumulative probability reaches CumTarget)
        int n = inp.Lambda is null ? inp.Customers : table.Count;

        // ---- 1. draw every customer's arrival, service time and priority ----
        var prioRng = new Random(unchecked(inp.Seed * 31 + 7)); // created once, outside the loop
        var draws = new List<SimCustomer>(n);
        double clock = 0;
        for (int i = 0; i < n; i++)
        {
            var aRns = new List<double>();
            var sRns = new List<double>();
            double rn = double.NaN;
            double ia;
            if (i == 0) ia = 0; // first customer arrives at time 0
            else if (inp.Lambda is not null) { rn = rng.NextDouble(); ia = Lookup(table, rn); }
            else
            {
                ia = Sample(inp.Arrival!, rng, aRns);
                if (inp.Round) ia = Math.Round(ia, MidpointRounding.AwayFromZero);
            }

            double sv = Sample(inp.Service, rng, sRns);
            if (inp.Round) sv = Math.Max(1, Math.Round(sv, MidpointRounding.AwayFromZero));

            double pr = double.NaN;
            int priority = 0;
            if (inp.Priority)
            {
                pr = prioRng.NextDouble();
                priority = (int)(3 * pr) + 1;
            }

            clock += ia;
            draws.Add(new SimCustomer(i + 1, i < table.Count ? table[i] : null, rn,
                ia, clock, sv, 0, 0, 0, 0, aRns.ToArray(), sRns.ToArray(), pr, priority));
        }

        // ---- 2. serve them: FCFS, or by priority when priorities are assigned ----
        var list = inp.Priority ? ServeByPriority(draws, c) : ServeFcfs(draws, c);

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

    // FCFS: in arrival order, to the lowest-numbered idle server, otherwise the one that frees up first
    static List<SimCustomer> ServeFcfs(List<SimCustomer> draws, int c)
    {
        var freeAt = new double[c];
        var list = new List<SimCustomer>(draws.Count);
        foreach (var d in draws)
        {
            int s = -1;
            for (int k = 0; k < c; k++) if (freeAt[k] <= d.Arrival + 1e-12) { s = k; break; }
            if (s < 0) { s = 0; for (int k = 1; k < c; k++) if (freeAt[k] < freeAt[s]) s = k; }
            double start = Math.Max(d.Arrival, freeAt[s]);
            list.Add(d with { Start = start, End = start + d.Service, Server = s + 1, IdleFrom = freeAt[s] });
            freeAt[s] = start + d.Service;
        }
        return list;
    }

    // Non-preemptive priority: each time a server is free, it takes the waiting customer with the
    // smallest priority number (1 = highest); ties go to the earlier arrival.
    static List<SimCustomer> ServeByPriority(List<SimCustomer> draws, int c)
    {
        var freeAt = new double[c];
        var done = new SimCustomer[draws.Count];
        var waiting = new List<SimCustomer>();
        int next = 0; // next customer (in arrival order) not yet in the line
        for (int served = 0; served < draws.Count; served++)
        {
            double t = freeAt.Min();
            if (waiting.Count == 0) t = Math.Max(t, draws[next].Arrival); // nobody waiting: wait for the next arrival
            while (next < draws.Count && draws[next].Arrival <= t + 1e-12) waiting.Add(draws[next++]);

            var pick = waiting.OrderBy(x => x.Priority).ThenBy(x => x.Arrival).ThenBy(x => x.Id).First();
            waiting.Remove(pick);

            int s = 0;
            for (int k = 0; k < c; k++) if (freeAt[k] <= t + 1e-12) { s = k; break; }
            done[pick.Id - 1] = pick with { Start = t, End = t + pick.Service, Server = s + 1, IdleFrom = freeAt[s] };
            freeAt[s] = t + pick.Service;
        }
        return [.. done];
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
    // Every uniform random number used is added to `rns` so the trace table can show it.
    static double Rn(Random r, List<double>? rns)
    {
        double u = 1.0 - r.NextDouble(); // (0, 1], so ln(RN) is always defined
        rns?.Add(u);
        return u;
    }

    public static double Sample(DistSpec d, Random r, List<double>? rns = null) => d.Kind switch
    {
        DistKind.Exponential => -d.Mean * Math.Log(Rn(r, rns)),
        DistKind.Uniform => d.Min + (d.Max - d.Min) * Rn(r, rns),
        DistKind.Normal or DistKind.General => NormalVariate(d.Mean, Math.Sqrt(d.Var), r, rns),
        DistKind.Gamma => GammaVariate(d.K, d.Theta, r, rns),
        _ => d.Mean, // deterministic
    };

    // Box–Muller: Z = √(−2·ln RN₁)·cos(2π·RN₂), X = μ + σ·Z ; re-drawn while X ≤ 0 (times cannot be negative)
    static double NormalVariate(double mean, double sd, Random r, List<double>? rns)
    {
        if (sd <= 0) return mean;
        for (int i = 0; i < 100; i++)
        {
            rns?.Clear();
            double z = Math.Sqrt(-2 * Math.Log(Rn(r, rns))) * Math.Cos(2 * Math.PI * Rn(r, rns));
            double x = mean + sd * z;
            if (x > 0) return x;
        }
        return 1e-9;
    }

    // X = −(1/β)·ln(RN₁·…·RNₖ) with β = 1/θ ; summed as logs so the product cannot underflow
    static double GammaVariate(double k, double theta, Random r, List<double>? rns)
    {
        int n = Math.Max(1, (int)Math.Round(k));
        double lnProduct = 0;
        for (int i = 0; i < n; i++) lnProduct += Math.Log(Rn(r, rns));
        return -theta * lnProduct;
    }
}
