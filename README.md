# Queueing Calculator & Stochastic Simulation (.NET)

A queueing theory lab built with **ASP.NET Core Blazor** (C#, .NET 10).
It has two tools:

| Page | URL | What it does |
|------|-----|--------------|
| Home | `/` | Landing page for the project |
| **Queueing Model** (calculator) | `/calculator` | Steady-state results from the formulas |
| **Stochastic Simulation** | `/simulator` | Simulates customers one by one (trace table, Gantt chart, measures) |

---

## 1. How to run it on your system

### Requirements
- **.NET 10 SDK**: download from https://dotnet.microsoft.com/download
- Check it is installed:
  ```
  dotnet --version
  ```
  It should print `10.x.x`.

### Run the app
```
cd QueueApp
dotnet run
```
Then open **http://localhost:5000** in your browser.
Stop the app with `Ctrl + C`.

> If the build says *"file is being used by another process"*, the app is already running.
> Close the other terminal (or stop `QueueApp.exe`) and run again.

### Run the tests
From the project root folder:
```
dotnet run --project tests/QueueApp.Tests
```
It prints PASS/FAIL counts for each section.

---

## 2. Models we implemented

Notation **A/B/c**: A = arrival distribution, B = service distribution, c = number of servers.
**M** = Markovian (Poisson arrivals / exponential service), **G** = general distribution.

| Model | Method used | Servers |
|-------|-------------|---------|
| **M/M/1** | Standard M/M/1 formulas | 1 |
| **M/M/c** | Erlang C | c |
| **M/G/1** | Pollaczek–Khinchin | 1 |
| **M/G/c** | Allen–Cunneen approximation | c |
| **G/G/1** | Kingman approximation | 1 |
| **G/G/c** | Allen–Cunneen approximation | c |

**Calculator outputs:** ρ (utilization), Lq, Wq, L, W, P₀, and Pc for multi-server models.
If **ρ ≥ 1** the system is unstable. The page then explains why and suggests a fix
(shorter service time, more servers, or a longer inter-arrival time).

**Distributions you can choose:** Poisson / Exponential, Gamma, Uniform, Normal,
and General (mean & variance). General is on the calculator only: its formulas need just the mean
and variance, but a simulation needs a named distribution to draw random numbers.

All formulas are written out in [formula.md](formula.md).

---

## 3. Simulator

The simulator runs a **discrete-event simulation** for the same six models
(M/M/1, M/M/c, M/G/1, M/G/c, G/G/1, G/G/c).

How it works:
1. **Poisson arrivals** (every M model, and G/G models when Poisson is chosen): it builds a
   **Poisson CDF lookup table** for λ. Each row of the table is one customer.
   A random number picks the inter-arrival time from the table.
2. **Other arrivals** (Gamma, Uniform, Normal): inter-arrival times are drawn from the
   chosen distribution's formula, for the number of customers you enter.
3. **Service times** are drawn from exponential (M) or the chosen distribution (G).
4. Customers are served **FCFS** (first come, first served). You can turn on **priority**
   (1 = highest, 3 = lowest). It is non-preemptive, so a customer being served is never interrupted.
5. When a server becomes free it takes the next customer, and the simulator records arrival, service start,
   wait, end and server for each customer.

**Simulator outputs:** a trace table for each customer, a Gantt chart of the servers,
and performance measures (averages of wait, time in system and utilization).

---

## 4. Core files

```
QueueApp/
  Program.cs                      App startup
  Core/
    QueueCalculator.cs            ★ All analytical formulas (M/M/1 … G/G/c), Erlang C,
                                    stability check, input parsing
    QueueSimulator.cs             ★ Poisson lookup table, random-variate generation,
                                    discrete-event simulation, priority queue
  Components/
    QueueForm.cs                  Page state (inputs/results) + number/unit formatting
    Pages/Home.razor              Landing page
    Pages/Calculator.razor        Queueing Model page (inputs → results / unstable warning)
    Pages/Simulator.razor         Simulation page (trace table, Gantt chart, comparison)
    Shared/                       Reusable UI: input fields, toggles, charts, icons
    Layout/                       Sidebar and page layout
  wwwroot/app.css                 Styles
tests/QueueApp.Tests/Program.cs   Tests: textbook examples, an independent oracle and Little's law
formula.md                        Every formula used
```

### How the logic flows
- **Calculator:** `Calculator.razor` collects inputs → `QueueForm` builds a `ParsedInput` →
  `QueueCalculator.Calculate()` computes λ, μ, ρ → checks stability → applies the model's formula →
  returns a `Result` with `Metrics` (Lq, Wq, L, W …) shown on the page.
- **Simulator:** `Simulator.razor` collects inputs → `QueueSimulator.Run()` builds the Poisson table
  (or samples the G distribution) → generates arrival and service times → assigns each customer to a free server →
  returns a `SimResult` (customer list + measures) shown as a table and chart.