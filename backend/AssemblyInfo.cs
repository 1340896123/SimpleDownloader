using System.Runtime.Versioning;

// Native Thunder SDK and DPAPI remain Windows-only. A neutral TFM keeps RPC
// dependencies from selecting desktop/WPF assets that this headless service never uses.
[assembly: SupportedOSPlatform("windows")]
