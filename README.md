# U7

NinjaTrader 8 add-on that runs many prop-firm accounts in JJ Simon's style: one signal per account, risk and RR by account
stage, drawdown and payout tracking per firm plan, To-Do actions, monthly goals and a ledger.

- `addon/U7AddOn.cs` - the add-on. Copy to `Documents\NinjaTrader 8\bin\Custom\AddOns\`, compile (F5), Control Center > New > U7.
- `docs/README.md` - install, use, change history. `docs/VALIDATION.md` - checks for the practice month. `docs/ROADMAP.md` - practice -> strategy -> live.
- `research/` - strategy research scripts and results on MNQ 1-minute data (data itself not included). `research/ntstub/` - stand-in NinjaTrader classes used to type-check and unit-test the engine without NinjaTrader.

Market data, account names and live trading data are not stored in this repository.
