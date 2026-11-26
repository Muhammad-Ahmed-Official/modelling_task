# Formulas

All formulas used by the app, in the order the code applies them.

- **Queueing Model** page: `QueueApp/Core/QueueCalculator.cs`
- **Simulator** page: `QueueApp/Core/QueueSimulator.cs`

Notation: λ = arrival rate, μ = service rate (per server), c = number of servers,
E[A] / σa² = mean / variance of the inter-arrival time, E[S] / σs² = mean / variance of the service time.

---

## 1. Inputs → means and variances

| Distribution | Parameters | Mean | Variance |
|---|---|---|---|
| Poisson arrivals / Exponential | mean time m | m | m² |
| Gamma (calculator) | shape k, scale θ | k·θ | k·θ² |
| Gamma (simulator) | mean, variance | mean | variance |
| Uniform | min a, max b | (a+b)/2 | (b−a)²/12 |
| Mean & variance (general) | mean, variance | mean | variance |

Rates and squared coefficients of variation:

```
λ   = 1 / E[A]
μ   = 1 / E[S]
Ca² = σa² / E[A]²
Cs² = σs² / E[S]²
```

Unit conversions (calculator): every value is converted to minutes, then to the output unit.
Times are divided by (minutes per unit), variances by (minutes per unit)².

---

## 2. Queueing Model (analytical, steady state)

### Utilization (all models)

```
ρ = λ / (c·μ)          (c = 1 for single-server models)
```

The system is **stable only if ρ < 1**. If ρ ≥ 1 no metrics are calculated and the page suggests
(ρ within 10⁻⁹ of 1 also counts as unstable, so unit-conversion rounding cannot turn ρ = 1 into 0.9999999999999998):

```
shorten the service time   : mean service time < c / λ          (same as μ > λ/c)
add servers                : c ≥ ⌊λ/μ⌋ + 1, same service time   (M/M/c, M/G/c or G/G/c)
lengthen the arrival time  : mean inter-arrival time > 1 / (c·μ)  (same as λ < c·μ)
```

The suggestions are given as **times**, the same quantity the input boxes take, and each one alone is enough.
Example (M/M/1, arrival 0.1 hr, service 2.1 hr, ρ = 21): service time < 0.1 hr, or c ≥ 22 with service still 2.1 hr,
or arrival time > 2.1 hr.

ρ ≥ 0.8 is flagged as "heavily loaded".

### M/M/1 — exact

```
L   = ρ / (1 − ρ)
Lq  = ρ² / (1 − ρ)
W   = 1 / (μ − λ)
Wq  = ρ / (μ − λ)
P₀  = 1 − ρ
```

### M/M/c — Erlang C (exact)

```
a   = λ / μ                                   (offered load)
P₀  = [ Σ_{n=0}^{c−1} aⁿ/n!  +  (aᶜ/c!)·c/(c − a) ]⁻¹
Pc  = (aᶜ/c!)·c/(c − a)·P₀                    (probability an arrival must wait)
Lq  = Pc·ρ / (1 − ρ)
Wq  = Lq / λ
W   = Wq + 1/μ
L   = λ·W
```

### M/G/1 — Pollaczek–Khinchin (exact)

```
Lq  = (λ²·σs² + ρ²) / (2(1 − ρ))
Wq  = Lq / λ
W   = Wq + 1/μ
L   = λ·W
P₀  = 1 − ρ
```

### M/G/c — Allen–Cunneen (approximation)

```
Cs²         = σs² / E[S]²
a, P₀, Pc   = as in M/M/c
Wq(M/M/c)   = Pc / (c·μ − λ)
Wq          = Wq(M/M/c) · (1 + Cs²) / 2
Lq          = λ·Wq
W           = Wq + E[S]
L           = λ·W
```

### G/G/1 — Kingman (approximation)

```
Ca² = σa² / E[A]²,   Cs² = σs² / E[S]²
Wq  = (ρ / (1 − ρ)) · ((Ca² + Cs²) / 2) · E[S]
Lq  = λ·Wq
W   = Wq + E[S]
L   = λ·W
P₀  = 1 − ρ
```

### G/G/c — Allen–Cunneen (approximation)

```
Ca² = σa² / E[A]²,   Cs² = σs² / E[S]²
a, P₀, Pc   = as in M/M/c
Wq(M/M/c)   = Pc / (c·μ − λ)
Wq          = Wq(M/M/c) · (Ca² + Cs²) / 2
Lq          = λ·Wq
W           = Wq + E[S]
L           = λ·W
```

With c = 1 this is exactly Kingman (G/G/1); with Poisson arrivals (Ca² = 1) it is exactly M/G/c.

---

## 3. Simulator (event-by-event, FCFS, c servers)

### 3.1 Poisson CDF lookup table (M arrivals)

For the arrival parameter λ (the mean inter-arrival time entered, in the chosen time unit):

```
P(X = k)        = e^(−λ)·λᵏ / k!              computed as P(0) = e^(−λ),  P(k) = P(k−1)·λ/k
Cumulative(k)   = Σ_{i=0}^{k} P(X = i)
Lookup(k)       = 0                           for k = 0
                = Cumulative(k−1) + 0.00001   for k ≥ 1
```

Rows k = 0, 1, 2 … are added until `Cumulative(k) ≥ 0.99999`.
**Number of customers = number of rows, capped at 10** (e.g. λ = 1.3 → k = 0…8 → 9 customers; a table with 13 rows → 10 customers).

### 3.2 Generating inter-arrival times

```
customer 1      : inter-arrival = 0   (arrives at time 0)
customer i ≥ 2  : draw R ~ U[0,1),  inter-arrival = k  such that  Lookup(k) ≤ R < Cumulative(k)
```

So the mean inter-arrival time of the simulation is the Poisson mean, λ.

All simulator models (M/M/1, M/M/c) use these Poisson arrivals and exponential service.

### 3.3 Event logic (per customer i)

```
Arrivalᵢ     = Arrivalᵢ₋₁ + InterArrivalᵢ
Server       = lowest-numbered idle server (free time ≤ Arrivalᵢ),
               otherwise the server that becomes free first
Startᵢ       = max(Arrivalᵢ, free time of that server)
Endᵢ         = Startᵢ + Serviceᵢ
Waitᵢ        = Startᵢ − Arrivalᵢ               (time in queue)
Responseᵢ    = Startᵢ − Arrivalᵢ               (arrival → first service, FCFS)
Turnaroundᵢ  = Endᵢ − Arrivalᵢ                 (time in system)
Server idle  = from the server's previous End to Startᵢ   (grey bar in the Gantt chart)
```

With "Round times to whole units" on (default, as in the reference screenshots):
`inter-arrival = round(x)` and `service = max(1, round(x))`.

### 3.4 Random variates

```
Exponential(mean m)   : x = −m · ln(1 − R)
Uniform(a, b)         : x = a + (b − a)·R
Gamma(mean, var)      : shape k = mean²/var, scale θ = var/mean, Marsaglia–Tsang method
                        (k < 1: Gamma(k) = Gamma(k+1)·R^(1/k))
```

R, R₁, R₂ ~ U[0,1) from `System.Random(seed)`; the same seed reproduces the same run.

### 3.5 Performance measures (n customers, T = last End time)

```
Avg inter-arrival time  = Σ InterArrival / n
Avg service time        = Σ Service / n
Avg wait time (Wq)      = Σ Wait / n
Avg response time       = Σ Response / n
Avg turnaround (W)      = Σ Turnaround / n
Avg queue length (Lq)   = Σ Wait / T          (time-average number waiting)
Avg number in system (L)= Σ Turnaround / T
Server utilization (ρ)  = Σ Service / (c·T)
Utilization of server k = Σ Service on server k / T
Customers who waited    = count(Wait > 0)
Maximum queue length    = max of the waiting-line size (+1 when a waiting customer arrives, −1 when they start)
Total simulated time    = T
```

### 3.6 Theory vs simulation

The simulator also evaluates Section 2 with the **same means/variances the simulation draws from**
(for M arrivals: mean inter-arrival = λ) and shows

```
Diff = (Simulated − Theory) / Theory × 100%
```

for ρ, Lq, L, Wq and W.
If the theoretical ρ ≥ 1 the queue is reported as UNSTABLE. Short runs (few customers) and rounding
make the simulated values differ from theory; the differences shrink as the number of customers grows.
