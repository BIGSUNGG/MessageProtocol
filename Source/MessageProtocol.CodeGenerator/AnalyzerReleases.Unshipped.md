; Unshipped analyzer release
; <https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md>

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
MSGPROT019 | MessageProtocol | Error | Message type must be accessible at the module level
MSGPROT020 | MessageProtocol | Error | Message member name collides with a generated member
MSGPROT021 | MessageProtocol | Error | Collection element type occupies zero wire bytes
MSGPROT022 | MessageProtocol | Error | Dictionary/HashSet key type cannot be ordered deterministically
MSGPROT023 | MessageProtocol | Error | [VarInt] is only supported on int/uint/long/ulong members
MSGPROT024 | MessageProtocol | Error | Assembly protocol scope id must be a non-empty string constant
