# Queueing Model – Test Report

What was tested: the **Queueing Model** page (calculator), i.e. `QueueApp/Core/QueueCalculator.cs`,
the form logic behind the page (`QueueApp/Components/QueueForm.cs`) and the JSON API (`/api/calculate`).
The Simulator page was **not** part of this test.

**Result: 184,287 checks, 0 failed** (after 2 bugs were found and fixed, see section B).

> **Models (6):** M/M/1, M/M/c, M/G/1, M/G/c, G/G/1 and **G/G/c**. G/G/c was added after the first test round.
> It uses the Allen–Cunneen approximation `Wq = Wq(M/M/c)·(Ca²+Cs²)/2`, and every section below now covers it.

---

## How to run the tests yourself

```
dotnet run --project tests/QueueApp.Tests
```

The test is a small console program in `tests/QueueApp.Tests/Program.cs`. It calls the real calculator code and prints
`PASS`/`FAIL` per section plus a total. The exit code is 0 when everything passes.
(If the app is already running, Windows locks `QueueApp.exe`. Stop the app first, or add
`--artifacts-path <some temp folder>` to build into a different folder.)

---

## A. How the tests work

The test never compares the code with itself. Every expected value comes from one of three independent sources:

1. **Hand-worked textbook examples.** The numbers are written out in the test and in the table below.
   The M/M/c numbers were also re-checked separately in Python.
2. **An independent "oracle".** The same formulas, re-written in a *different textbook form*:
   - M/M/c, M/G/c, G/G/c: factorial form `Lq = P0·aᶜ·ρ / (c!·(1−ρ)²)` (the app uses Erlang C `Pc·ρ/(1−ρ)`).
   - M/G/1: `Wq = λ·E[S²] / (2(1−ρ))` (the app uses `Lq = (λ²σ² + ρ²)/(2(1−ρ))`).
   - M/M/1: `L = λ/(μ−λ)`, `Wq = λ/(μ(μ−λ))` (the app uses ρ-forms).
3. **Rules that must always hold**, whatever the formula: Little's law, ρ < 1, and that models agree when they describe the same queue.

### Section 1 – Textbook examples (81 checks)

| Model | Input | Expected (hand-worked) |
|---|---|---|
| M/M/1 | arrival mean 3 min, service mean 2 min, output hours | λ=20/hr, μ=30/hr, ρ=2/3, L=2, Lq=1.3333, W=0.1 hr, Wq=0.0667 hr, P₀=1/3 |
| M/M/1 | same, output minutes / seconds | W = 6 min = 360 s, Wq = 4 min = 240 s |
| M/M/3 | arrival 6 min (λ=10/hr), service 15 min (μ=4/hr) | a=2.5, ρ=0.8333, P₀=1/22.25=0.04494, Pc=0.70225, Lq=3.51124, Wq=0.35112 hr, W=0.60112 hr, L=6.01124 |
| M/G/1 (M/D/1) | arrival 3 min, service constant 2 min (variance 0) | Lq = ρ²/(2(1−ρ)) = 0.6667 (half of M/M/1), Wq = 2 min |
| M/G/1 | arrival 3 min, service Uniform(1, 3) min (mean 2, σ²=1/3) | Lq = 13/18 = 0.7222, Wq = 2.1667 min |
| M/G/2 | arrival 1 min, service Gamma k=2, θ=0.75 (mean 1.5, Cs²=0.5) | ρ=0.75, P₀=1/7, Pc=0.6429, Wq=1.4464 min, W=2.9464 min |
| G/G/2 | arrival Uniform(0.5, 1.5) (Ca²=1/12), service Gamma k=2, θ=0.75 (Cs²=0.5) | ρ=0.75, P₀=1/7, Pc=0.6429, Wq(M/M/2)=27/14, Wq = 27/14·(1/12+1/2)/2 = 0.5625 min, W=2.0625 min |
| G/G/1 | arrival Uniform(2, 6), service Gamma k=4, θ=0.75 | Ca²=1/12, Cs²=1/4, ρ=0.75, Wq=1.5 min, Lq=0.375, W=4.5 min, L=1.125 |

### Section 2 – Random cases vs the independent oracle (114,000 checks)

2,000 random cases **per model** (12,000 in total). Each case picks random:
- ρ between 0.01 and 0.99
- number of servers c from 1 to 50 (M/M/c, M/G/c, G/G/c)
- mean service time from 0.1 to 100 minutes
- distribution for each model's allowed set: Poisson/Exponential, Gamma (k 0.2–10), Uniform, Mean & variance (σ² up to 3·mean²)
- output unit: hours / minutes / seconds

For each case it compares λ, μ, ρ, Lq, Wq, L, W, P₀ and Pc against the oracle (tolerance 1e-7 relative).
**Result: 0 mismatches for all 6 models.**

### Section 3 – Rules that must always hold (57,000 checks)

1,000 random stable cases per model, with ρ from 0.001 to 0.999 and c up to 50:
- `L = λ·W` and `Lq = λ·Wq` (Little's law)
- `W = Wq + 1/μ` and `L = Lq + λ/μ`
- `ρ = λ/(c·μ)` and ρ < 1
- no negative values; 0 < P₀ ≤ 1; 0 ≤ Pc ≤ 1; every value finite

### Section 4 – Models must agree (13,003 checks)

500 random cases. These must give **identical** results:
- M/M/1 = M/M/c (c=1) = M/G/1 (exponential) = M/G/c (c=1, exponential) = G/G/1 (Poisson/exponential)
  = M/G/1 (Gamma k=1) = G/G/1 (mean & variance with σ² = mean²) = G/G/c (c=1, Poisson/exponential)
- M/G/c with c=1 = M/G/1, and G/G/1 with Poisson arrivals = M/G/1 (general service)
- M/G/c with exponential service = M/M/c (c = 1..20)
- G/G/c with c=1 = G/G/1 (Kingman), for any arrival and service variance
- G/G/c with Poisson arrivals = M/G/c (c = 1..20)

The expected direction of change is also checked:
- More variable service means a longer wait: M/D/1 < M/M/1 < M/G/1 (σ²=16).
- More servers at the same load (ρ=0.8) means a shorter wait.
- In G/G/3, more variable arrivals mean a longer wait: constant arrivals < Poisson < bursty (σ²=4).

### Section 5 – Units (30 checks)

- The same queue (λ=20/hr, μ=30/hr) entered **6 ways** gives the same λ, μ and W: mean in minutes, hours or seconds, and rate per hour, minute or second.
- Gamma θ in hours/seconds, Uniform in seconds, and Mean & variance in hours all give the right mean. The variance (unit²) is converted correctly.
- Changing only the output unit leaves L the same and scales W by 60 and 3600, as expected.

### Section 6 – ρ ≥ 1 (unstable) handling (122 checks)

For every model, when ρ ≥ 1 the result must be:
- `Ok = false` and the error says "unstable"
- the reported ρ is correct
- **no** Lq/Wq/L/W/P₀ (they cannot exist)
- λ and μ still returned (the page needs them for its suggestions)

Cases tested:
- ρ = 1 exactly, for all 6 models (G/G/c with c = 5 and c = 50)
- ρ above 1: 1.0001, 1.25, 1.5 (incl. G/G/2), 2, 10
- ρ = 1 reached through unit conversion: 0.1 hr vs 6 min, 360 s vs 6 min, 1/3 hr vs 20 min, rate 7/hr vs 7/hr, θ in seconds, Uniform in seconds
- 3,600 cases of λ = μ entered in seconds vs minutes
- 40,000 cases of hours typed with 3 decimals vs the same time typed in minutes
- M/M/c with λ = c·μ exactly, for c = 1..50

ρ just below 1 (0.9999) is **accepted** for every model (G/G/c with c = 20) and gives large but finite answers (M/M/1: L = 9999 exactly).

**Suggestions on the "unstable" page:** 2,000 random unstable M/M/c cases. Each of the 3 suggestions on the page must make the queue stable when applied:
- add servers: `c ≥ ⌊λ/μ⌋ + 1`, same service time
- shorten the service time: mean service time `< c/λ` (just below is stable, exactly at the limit is still ρ = 1)
- lengthen the arrival time: mean inter-arrival time `> 1/(c·μ)` (same check at the limit)

The example from review (M/M/1, arrival 0.1 hr, service 2.1 hr, ρ = 21) is also a test:
- limits shown: service < 0.1 hr, c ≥ 22, arrival > 2.1 hr
- 0.09 hr service with 1 server is stable; 2.1 hr service with 22 servers is stable but with 21 it is not; 2.2 hr arrivals is stable
- typing the rate 11 as a service *time* (11 hr) with 22 servers gives ρ = 5, still unstable. That mix-up is why the suggestions are now written as times.

### Section 7 – Invalid input via the API (25 checks)

Each must be **rejected with a clear message**, without crashing:
- mean 0, negative mean, rate 0
- Gamma k = 0, θ < 0
- Uniform max = min, max < min
- variance < 0, sd < 0
- servers 0, 51, 2.5, or missing (G/G/c: missing, 51)
- a number sent as text
- a distribution not allowed for the model (Gamma arrival in M/M/1, Uniform service in M/M/c, Uniform arrival in M/G/1)
- unknown model "GGX", bad output unit, bad mode, bad time unit
- missing field, body not an object

The API was also called on the running app:

| Request | HTTP status | Response |
|---|---|---|
| stable queue | 200 | `ok:true` |
| ρ = 1.5 | 400 | `ok:false` + unstable message |
| mean 0 | 400 | "arrival.params.value must be a number greater than 0" |
| broken JSON | 400 | "Input is not valid JSON" |

### Section 8 – Page form logic (26 checks)

Tests `QueueForm.Build()`, which is exactly what the Calculate button runs:
- **Rejected with the right message:** empty field, "abc", 0, negative, "NaN", "Infinity", servers 0, 1.5 or 51, Uniform max < min, empty Gamma k, variance −1.
- **Calculated correctly end-to-end:** textbook M/M/1, M/M/3, G/G/1 and G/G/2 values.
- **G/G/c on the page:** it is in the model list (6 models), shows the "Number of servers" field and rejects servers = 0.
- **Default input unit:** hours. Typing 3 and 2 means 3 hr and 2 hr.
- **ρ > 1:** returns the "unstable" result. It does not crash or throw.
- **Switching model:** GG1 → MM1 resets the distributions to Poisson/Exponential.
- **Formatting:** ρ = 1.5 is shown as "150.00%", and a missing value as "–".

---

## B. Bugs found and fixed

The cause of both bugs is floating-point rounding when ρ is **exactly 1**.

### 1. ρ = 1 could be shown as "stable" with huge numbers

Example on the page: arrival mean **0.54 min**, service mean **0.009 hr** (= 0.54 min, so ρ should be 1).
After converting units, the computer got ρ = 0.9999999999999998. That passed the `ρ >= 1` check, so the page said
"stable" and showed L ≈ 4.5 × 10¹⁵ customers.
Before the fix, the tests found 467 of 3,600 second-vs-minute cases and 23,479 hour-vs-minute typed cases slipping through.

**Fix** (`QueueApp/Core/QueueCalculator.cs`): ρ within 1e-9 of 1 now counts as unstable.
```csharp
public const double Epsilon = 1e-9;
public static bool IsUnstable(double rho) => rho >= 1.0 - Epsilon;
...
if (IsUnstable(rho))   // was: if (rho >= 1.0)
```

### 2. "Add more servers" suggestion could be one too low

When λ/μ should be exactly 3, the computer got 2.9999999999999996. The page then said "c ≥ 3", but 3 servers gives ρ = 1, which is still unstable.
The right answer is 4. This showed up in 7 of 2,000 cases.

**Fix** (`QueueApp/Components/Pages/Home.razor`):
```
c ≥ ⌊λ/μ + Epsilon⌋ + 1      (was ⌊λ/μ⌋ + 1)
```

After both fixes, every case passes.

---

## C. Things noticed but NOT changed (for you to decide)

1. **Uniform min must be > 0.** Uniform(0, 4) is a normal textbook service time, but the page and API reject min = 0 ("must be greater than 0").
2. **Display rounding.**
   - Step values use 6 decimals and the result cards use 4. A very small value, e.g. Wq = 0.00003 hours, shows as `0.0000`. The other-unit line under it still shows the real value.
   - ρ between 0.9999995 and 0.999999999 is shown as "1" / "100.00%" but labelled stable. That is correct maths, but it looks odd on screen.
3. **Simulator page** still uses `TheoryRho >= 1` without the tolerance (`Simulator.razor` lines 102, 171, 208). It was not changed because only the Queueing Model was in scope.
4. **M/G/c, G/G/1 and G/G/c are approximations** (Allen-Cunneen, Kingman, Allen-Cunneen). The tests prove the code computes these formulas correctly. They do not prove the formulas are exact, because by design they are not. They all reduce to the exact M/M/1, M/M/c and M/G/1 results where they should (Section 4).
5. **The Razor page itself was not clicked through in a browser.**
   - Tested: the calculator, the form validation and the suggestion formulas the page uses.
   - Not tested: the HTML layout.
