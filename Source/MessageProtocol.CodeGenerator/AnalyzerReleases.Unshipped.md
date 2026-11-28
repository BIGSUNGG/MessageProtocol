; Unshipped analyzer release
; <https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md>

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MSGPROT019 | MessageProtocol | Error | Message type must be accessible at the module level
MSGPROT020 | MessageProtocol | Error | Message member name collides with a generated member
MSGPROT021 | MessageProtocol | Error | Collection element type occupies zero wire bytes
