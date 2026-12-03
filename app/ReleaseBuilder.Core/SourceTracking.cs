namespace ReleaseBuilder.Core;

// Persisted with the project profile. An omitted entry distinguishes a deliberate
// removal from a file that has appeared since the previous inspection.
public sealed record TrackedSource(string Group, string Path, string Fingerprint, bool Omitted = false);
public sealed record SourceChange(string Key, string Description);
