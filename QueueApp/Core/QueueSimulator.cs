namespace QueueApp.Core;

public record PoissonRow(int K, double Cum, double Lookup);

/// One uninterrupted stretch of service on one server.
public record Segment(double Start, double End, int Server);

public record SimCustomer(int Id, PoissonRow? Row, double InterArrival, double Arrival,
    double Service, double Start, double End, int Server, double IdleFrom,
    double[] ArrivalRns, int Priority = 0, Segment[]? Segments = null)
{
    /// Service stretches in time order (more than one when the customer was preempted).
    public Segment[] Parts => Segments is { Length: > 0 } ? Segments : [new(Start, End, Server)];
    public bool Interrupted => Parts.Length > 1;

    public double Wait => End - Arrival - Service;   // all time in the line (before and between service stretches)
    public double Response => Start - Arrival;       // arrival -> first moment of service
    public double Turnaround => End - Arrival;       // time in system

    /// Periods spent waiting in the line: arrival -> first service, and every gap after a preemption.
    public IEnumerable<(double From, double To)> WaitIntervals()
    {
        double from = Arrival;
        foreach (var p in Parts)
        {
            if (p.Start - from > 1e-9) yield return (from, p.Start);
            from = p.End;
        }
    }
}

public record SimMeasures(
    double AvgInterArrival, double AvgService, double AvgWait, double AvgResponse, double AvgTurnaround,
    double Lq, double L, double Utilization, double[] ServerUtilization,
    int Waited, double MaxWait, int MaxQueue, double TotalTime);

public record SimInput(string Model, int Servers, string Unit, double? Lambda, DistSpec? Arrival,
    DistSpec Service, int Customers, int Seed, bool Round, bool Priority = false);

public record SimResult(SimInput Input, string ModelName, List<SimCustomer> Customers, SimMeasures Sim);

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
        var prioRng = new Random(unchecked(inp.Seed * 31 + 7));
        var draws = new List<SimCustomer>(n);
        double clock = 0;
        for (int i = 0; i < n; i++)
        {
            var aRns = new List<double>();
            double ia;
            if (i == 0) ia = 0; // first customer arrives at time 0
            else if (inp.Lambda is not null) ia = Lookup(table, rng.NextDouble());
            else
            {
                ia = Sample(inp.Arrival!, rng, aRns);
                if (inp.Round) ia = Math.Round(ia, MidpointRounding.AwayFromZero);
            }

            double sv = Sample(inp.Service, rng);
            if (inp.Round) sv = Math.Max(1, Math.Round(sv, MidpointRounding.AwayFromZero));

            int priority = inp.Priority ? (int)(3 * prioRng.NextDouble()) + 1 : 0;

            clock += ia;
            draws.Add(new SimCustomer(i + 1, i < table.Count ? table[i] : null,
                ia, clock, sv, 0, 0, 0, 0, aRns.ToArray(), priority));
        }

        // ---- 2. serve them: FCFS, or by preemptive priority when priorities are assigned ----
        var list = inp.Priority ? ServeByPriority(draws, c) : ServeFcfs(draws, c);

        return new SimResult(inp, QueueCalculator.ModelName(inp.Model, c), list, Measure(list, c));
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

    // Preemptive priority (1 = highest). At every arrival and every service completion:
    //  - the best waiting customer (smallest priority number, then earlier arrival) takes a free server
    //    (the lowest-numbered one);
    //  - if every server is busy and that customer outranks the lowest-priority customer in service,
    //    that service is interrupted: the interrupted customer goes back to the line with the time it
    //    still needs, and the higher-priority customer starts at once on the freed server.
    static List<SimCustomer> ServeByPriority(List<SimCustomer> draws, int c)
    {
        const double eps = 1e-9;
        int n = draws.Count;
        var remaining = draws.Select(d => d.Service).ToArray();  // service still needed
        var segs = Enumerable.Range(0, n).Select(_ => new List<Segment>()).ToArray();
        var idleFrom = new double[n];
        var onServer = Enumerable.Repeat(-1, c).ToArray();       // customer on each server, -1 = idle
        var segStart = new double[c];                             // when the current stretch began
        var idleSince = new double[c];                            // when each server last became idle
        var waiting = new List<int>();
        var done = new SimCustomer[n];
        int next = 0, finished = 0;

        // order of service: priority, then arrival, then id (< 0 means a goes before b)
        int Rank(int a, int b) =>
            draws[a].Priority != draws[b].Priority ? draws[a].Priority.CompareTo(draws[b].Priority)
            : draws[a].Arrival != draws[b].Arrival ? draws[a].Arrival.CompareTo(draws[b].Arrival)
            : a.CompareTo(b);

        void Begin(int s, int i, double t)
        {
            if (segs[i].Count == 0) idleFrom[i] = idleSince[s];
            onServer[s] = i; segStart[s] = t;
        }

        void Stop(int s, double t) // end the current stretch on server s
        {
            int i = onServer[s];
            if (t - segStart[s] > 1e-12) segs[i].Add(new Segment(segStart[s], t, s + 1));
            remaining[i] -= t - segStart[s];
            onServer[s] = -1; idleSince[s] = t;
        }

        while (finished < n)
        {
            // next event: the earliest service completion or arrival
            double tC = double.PositiveInfinity;
            for (int s = 0; s < c; s++)
                if (onServer[s] >= 0) tC = Math.Min(tC, segStart[s] + remaining[onServer[s]]);
            double tA = next < n ? draws[next].Arrival : double.PositiveInfinity;
            double t = Math.Min(tC, tA);

            // every completion at time t
            for (int s = 0; s < c; s++)
            {
                int i = onServer[s];
                if (i < 0 || segStart[s] + remaining[i] > t + eps) continue;
                Stop(s, t);
                var p = segs[i];
                done[i] = draws[i] with
                {
                    Start = p[0].Start, End = t, Server = p[0].Server, IdleFrom = idleFrom[i], Segments = [.. p],
                };
                finished++;
            }
            // every arrival at time t
            while (next < n && draws[next].Arrival <= t + eps) waiting.Add(next++);

            // hand out servers, preempting where a waiting customer outranks one in service
            while (waiting.Count > 0)
            {
                int best = waiting[0];
                foreach (var w in waiting) if (Rank(w, best) < 0) best = w;

                int free = Array.IndexOf(onServer, -1);
                if (free >= 0)
                {
                    waiting.Remove(best);
                    Begin(free, best, t);
                    continue;
                }

                // every server busy: the lowest-ranked customer in service is the one to interrupt
                int victim = 0;
                for (int s = 1; s < c; s++) if (Rank(onServer[s], onServer[victim]) > 0) victim = s;
                if (draws[best].Priority >= draws[onServer[victim]].Priority) break; // nobody outranked

                int bumped = onServer[victim];
                Stop(victim, t);
                waiting.Remove(best);
                waiting.Add(bumped);
                Begin(victim, best, t);
            }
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
            rows.Add(new PoissonRow(k, cum, lookup));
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
            foreach (var p in x.Parts) busy[p.Server - 1] += p.End - p.Start;
            if (x.Wait > 1e-9) waited++;
            maxW = Math.Max(maxW, x.Wait);
        }

        // longest waiting line: +1 when a customer starts waiting, -1 when they (re)start service
        var ev = new List<(double T, int D)>();
        foreach (var x in c)
            foreach (var (from, to) in x.WaitIntervals()) { ev.Add((from, +1)); ev.Add((to, -1)); }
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
    // The uniform random numbers of an arrival draw are added to `rns` so the trace table can show them.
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
        DistKind.Normal => NormalVariate(d.Mean, Math.Sqrt(d.Var), r, rns),
        DistKind.Gamma => GammaVariate(d.K, d.Theta, r, rns),
        _ => throw new ArgumentOutOfRangeException(nameof(d), d.Kind, "unknown distribution"),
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
