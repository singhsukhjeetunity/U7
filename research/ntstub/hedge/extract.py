# Pulls the hedge guard code out of addon/U7AddOn.cs so it can be tested with stand-in NinjaTrader classes.
# From the repo root:  python3 research/ntstub/hedge/extract.py && cd research/ntstub/hedge &&
#   mcs -out:test.exe stub.cs hedge_class.cs eng.cs test.cs && mono test.exe
import os
here = os.path.dirname(os.path.abspath(__file__))
s = open(os.path.join(here, '..', '..', '..', 'addon', 'U7AddOn.cs'), encoding='utf-8').read()
a = s.index('    public static class PXHedge'); b = s.index('    public class PXRuntime')
open(os.path.join(here, 'hedge_class.cs'), 'w').write('using System; using System.Collections.Generic; using System.Linq;\nnamespace NinjaTrader.NinjaScript.AddOns {\n' + s[a:b] + '}\n')
a = s.index('        // ---------------- hedge guard'); b = s.index('        PXAccount AccountRow(string name)')
open(os.path.join(here, 'eng.cs'), 'w').write('using System; using System.Collections.Generic; using System.Linq; using NinjaTrader.Cbi;\nnamespace NinjaTrader.NinjaScript.AddOns { public partial class Eng {\n' + s[a:b] + '}}\n')
print('extracted')
