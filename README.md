# U7

NinjaTrader 8 add-on for trading many prop-firm accounts by hand: you press BUY or SELL, U7 picks the next account and its
size, stop and target by account stage. Tracks drawdown and payouts per firm plan, optimizes risk and RR per stage, and keeps
to-dos, monthly goals and a ledger.

- `addon/U7AddOn.cs` - the add-on. Copy to `Documents\NinjaTrader 8\bin\Custom\AddOns\`, compile (F5), Control Center > New > U7.
- `docs/README.md` - install, use, change history. `docs/VALIDATION.md` - checks on sim accounts. `docs/ROADMAP.md` - sim -> strategy indicator -> live.
- `research/` - strategy research scripts and results on MNQ 1-minute data (data itself not included). `research/ntstub/` - stand-in NinjaTrader classes used to type-check and unit-test the engine without NinjaTrader.

Market data, account names and live trading data are not stored in this repository.
