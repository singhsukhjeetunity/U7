#!/bin/bash
# Type-checks the WHOLE add-on, window included, against Microsoft's .NET Framework 4.8 reference assemblies (from nuget.org)
# with stand-ins for the NinjaTrader classes. It does not run the window and does not replace a compile in NinjaTrader.
set -e
here=$(cd "$(dirname "$0")" && pwd); w=$(mktemp -d); trap 'rm -rf "$w"' EXIT
curl -sSf -o "$w/ref.zip" https://api.nuget.org/v3-flatcontainer/microsoft.netframework.referenceassemblies.net48/1.0.3/microsoft.netframework.referenceassemblies.net48.1.0.3.nupkg
python3 -I -c "import sys,zipfile; zipfile.ZipFile(sys.argv[1]).extractall(sys.argv[2])" "$w/ref.zip" "$w/ref"
d=$w/ref/build/.NETFramework/v4.8
sed 's/public static GO GeneralOptions=new GO();/& public static System.Windows.Threading.Dispatcher RandomDispatcher;/' "$here/../nt.cs" > "$w/nt.cs"
refs=(); for x in mscorlib System System.Core System.Xml System.Xml.Linq WindowsBase PresentationCore PresentationFramework System.Xaml; do refs+=("-r:$d/$x.dll"); done
mcs -langversion:5 -nostdlib -noconfig -t:library -out:"$w/u7.dll" "${refs[@]}" "$w/nt.cs" "$here/ntwin.cs" "$here/../../../addon/U7AddOn.cs"
