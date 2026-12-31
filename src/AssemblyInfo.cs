using System.Reflection;
using System.Runtime.Versioning;

[assembly: AssemblyTitle("ModLink")]
[assembly: AssemblyProduct("ModLink")]
[assembly: AssemblyDescription("Minecraft Java modpack publisher and updater for Windows")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]
[assembly: AssemblyInformationalVersion("0.2.0")]

// Direct csc builds skip the framework metadata normally emitted by MSBuild.
// Declare the target so System.Net uses the 4.8 defaults for Windows TLS.
[assembly: TargetFramework(".NETFramework,Version=v4.8")]
