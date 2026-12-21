using Photodock.Core;

namespace Photodock.Agent;

internal static class Log
{
    private static readonly LocalLog File = new(Path.Combine(AppPaths.DataFolder, "agent.log"));

    public static void Write(string message) => File.Write(message);
}
