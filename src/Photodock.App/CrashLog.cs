using Photodock.Core;

namespace Photodock.App;

/// <summary>Local crash log. Separate from <see cref="App"/>, so it also works when the app's own start-up code fails.</summary>
internal static class CrashLog
{
    private static readonly LocalLog File = new(Path.Combine(AppPaths.DataFolder, "crash.log"));

    public static void Write(object error) => File.Write($"{typeof(CrashLog).Assembly.GetName().Version} {error}");
}
