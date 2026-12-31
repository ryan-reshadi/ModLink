using System.Runtime.Versioning;

// Direct csc builds skip the framework metadata normally emitted by MSBuild.
// Declare the target so System.Net uses the 4.8 defaults for Windows TLS.
[assembly: TargetFramework(".NETFramework,Version=v4.8")]
