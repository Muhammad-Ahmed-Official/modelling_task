# Queueing Calculator & Stochastic Simulation (.NET)

A queueing lab in one ASP.NET Core Blazor (interactive server) project, written in C#.

- **Queueing Model** (`/`): steady-state results for M/M/1, M/M/c (Erlang C), M/G/1 (Pollaczek–Khinchin),
  M/G/c (Allen–Cunneen), G/G/1 (Kingman) and G/G/c (Allen–Cunneen): ρ, P₀, Pc, Ca², Cs², Lq, Wq, L, W,
  stability check and suggestions when ρ ≥ 1.
- **Stochastic Simulation** (`/simulator`): event-by-event trace of an M/M/1 or M/M/c
  queue. M arrivals use a Poisson CDF lookup table (one customer per table row); shows the trace table,
  Gantt chart, performance measures and theory vs simulation.

All formulas are listed in [formula.md](formula.md).

```
QueueApp/
  Program.cs                     app setup + JSON API (POST /api/calculate)
  Core/QueueCalculator.cs        analytical formulas and input parsing
  Core/QueueSimulator.cs         Poisson lookup + discrete-event simulation
  Components/QueueForm.cs        page state (calculator + simulator) and formatting helpers
  Components/Layout/             sidebar layout
  Components/Pages/              Home (calculator), Simulator
  Components/Shared/             input fields, toggles, icons
  wwwroot/app.css                styles
```

## Run

Requires the .NET 10 SDK.

```
cd QueueApp
dotnet run
```

Then open http://localhost:5000.

The JSON API is available at `POST http://localhost:5000/api/calculate`. `model` is one of
`MM1`, `MMC`, `MG1`, `MGC`, `GG1`, `GGC`; `MMC`/`MGC`/`GGC` also need `"servers": c`. Distributions:
`poisson`/`exponential` (`mode`, `value`), `gamma` (`k`, `theta`, `thetaUnit`), `uniform` (`min`, `max`, `unit`),
`normal` (`mean`, `sd`, `unit`), `deterministic` (`value`, `unit`), `general` (`mean`, `variance`, `unit`).
