namespace Photodock.Core.Import;

/// <summary>Identity of a file on a phone for "already imported" checks: name, size and date taken.</summary>
public sealed record ImportItemKey(string Name, ulong SizeInBytes, DateTimeOffset Date);
