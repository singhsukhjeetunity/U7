# U7 roadmap

1. **Sim week on v13.5** (from Dec 23): runs untouched until it ends.
2. **v17 on sim:** install, then docs/VALIDATION.md, all boxes.
3. **The real signal rule.** U7 already shows when to click (v16), with a placeholder rule that has no edge. Replace
   `PXEngine.RuleSignal` once a rule is chosen.
4. **Trade by hand on sim** with the real rule until there are 30+ trades, and compare your average (Health checks) with
   the edge typed into the optimizer.
5. **Go live small:** 3 evals at 3 firms. Before buying, check each firm row against the firm's own page, and get written
   answers from Apex and Take Profit Trader if you use them.
6. **Scale up** in small steps after clean live weeks, then move to 50K plans and run the optimizer again.
