# Formulas

Notation: λ = arrival rate, μ = service rate (per server), c = number of servers,
E[A], σa² = mean and variance of the inter-arrival time, E[S], σs² = mean and variance of the service time.

---

# Part 1 — Queueing Calculator (steady state)

## 1.1 Inputs → mean and variance

| Distribution | Parameters | Mean | Variance |
|---|---|---|---|
| Poisson arrivals / Exponential service | mean time m | m | m² |
| Gamma | shape k, scale θ | k·θ | k·θ² |
| Uniform | min a, max b | (a+b)/2 | (b−a)²/12 |
| Normal | mean μ, std dev σ | μ | σ² |
| Mean & variance (general) | mean, variance | mean | variance |

Every input is converted to minutes, then to the output unit (times ÷ minutes per unit, variances ÷ (minutes per unit)²).

## 1.2 Common formulas (all models)

```
λ   = 1 / E[A]
μ   = 1 / E[S]
ρ   = λ / (c·μ)          (c = 1 for single-server models)
Ca² = σa² / E[A]²
Cs² = σs² / E[S]²
```

ρ ≥ 1 → unstable: no results are calculated. ρ ≥ 0.8 → heavily loaded.

## 1.3 M/M/1 — exact

```
L   = ρ / (1 − ρ)
Lq  = ρ² / (1 − ρ)
W   = 1 / (μ − λ)
Wq  = ρ / (μ − λ)
P₀  = 1 − ρ
```

## 1.4 M/M/c — Erlang C (exact)

```
a   = λ / μ
P₀  = [ Σ_{n=0}^{c−1} aⁿ/n!  +  (aᶜ/c!)·c/(c − a) ]⁻¹
Pc  = (aᶜ/c!)·c/(c − a)·P₀
Lq  = Pc·ρ / (1 − ρ)
Wq  = Lq / λ
W   = Wq + 1/μ
L   = λ·W
```

## 1.5 M/G/1 — Pollaczek–Khinchin (exact)

```
Lq  = (λ²·σs² + ρ²) / (2(1 − ρ))
Wq  = Lq / λ
W   = Wq + 1/μ
L   = λ·W
P₀  = 1 − ρ
```

## 1.6 M/G/c — Allen–Cunneen (approximation)

```
a, P₀, Pc   = as in M/M/c
Wq(M/M/c)   = Pc / (c·μ − λ)
Wq          = Wq(M/M/c) · (1 + Cs²) / 2
Lq          = λ·Wq
W           = Wq + 1/μ
L           = λ·W
```

## 1.7 G/G/1 — Kingman (approximation)

```
Wq  = (ρ / (1 − ρ)) · ((Ca² + Cs²) / 2) · E[S]
Lq  = λ·Wq
W   = Wq + 1/μ
L   = λ·W
P₀  = 1 − ρ
```

## 1.8 G/G/c — Allen–Cunneen (approximation)

```
a, P₀, Pc   = as in M/M/c
Wq(M/M/c)   = Pc / (c·μ − λ)
Wq          = Wq(M/M/c) · (Ca² + Cs²) / 2
Lq          = λ·Wq
W           = Wq + 1/μ
L           = λ·W
```

---

# Part 2 — Simulator (event by event)

Every input is converted to the simulation time unit (times × factor, variances × factor²).

## 2.1 Poisson arrivals — lookup table (M/M/1, M/M/c, M/G/1, M/G/c, and G/G/1, G/G/c with Poisson selected)

λ = the mean inter-arrival time entered.

```
P(k)            = e^(−λ)·λᵏ / k!        computed as P(0) = e^(−λ),  P(k) = P(k−1)·λ/k
Cumulative(k)   = P(0) + P(1) + … + P(k)
Lookup(k)       = 0                           for k = 0
                = Cumulative(k−1) + 0.00001   for k ≥ 1
```

Rows are added until Cumulative(k) ≥ 0.99999 (at most 1000 rows).
**Number of customers = number of table rows.**

```
customer 1      : inter-arrival = 0   (arrives at time 0)
customer i ≥ 2  : RN ~ U[0,1),  inter-arrival = smallest k with RN < Cumulative(k)
Arrivalᵢ        = Arrivalᵢ₋₁ + inter-arrivalᵢ
```

## 2.2 Random variates (other arrival distributions, all service times)

RN ~ U(0,1]. For these arrivals the number of customers is entered (at most 1000).

```
Exponential (mean m)           : X = −m · ln(RN)
Uniform(a, b)                  : X = a + (b − a)·RN
Normal(μ, σ)  (Box–Muller)     : Z = √(−2·ln RN₁) · cos(2π·RN₂),  X = μ + σ·Z
                                 (drawn again while X ≤ 0;  σ = 0 → X = μ)
Gamma(k, θ), k a whole number  : X = −θ · ln(RN₁ · RN₂ · … · RNₖ)
Mean & variance (general)      : Normal with σ = √variance
```

Round times (if selected): inter-arrival = round(X), service = max(1, round(X)).

## 2.3 Priority (if selected)

```
Priority = ⌊3·R⌋ + 1        → 1, 2 or 3   (1 = highest)
```

## 2.4 Per customer

```
Waitᵢ        = Startᵢ − Arrivalᵢ        (time in queue)
Responseᵢ    = Startᵢ − Arrivalᵢ        (= wait, non-preemptive)
Turnaroundᵢ  = Endᵢ − Arrivalᵢ          (time in system)
Server idle  = Startᵢ − time the server became free     (Gantt chart)
```

## 2.5 Results (n customers, T = End of the last customer)

```
Avg inter-arrival time     = Σ inter-arrival / n
Avg service time           = Σ service / n
Avg waiting time (Wq)      = Σ wait / n
Avg response time          = Σ response / n
Avg turnaround time (W)    = Σ turnaround / n
Avg queue length (Lq)      = Σ wait / T
Avg number in system (L)   = Σ turnaround / T
Utilization (ρ)            = Σ service / (c·T)
Utilization of server k    = busy time of server k / T
Customers who waited       = count(wait > 0)
Maximum wait               = max(wait)
Maximum queue length       = highest count (+1 when a waiting customer arrives, −1 when they start service)
Total simulated time       = T
```
