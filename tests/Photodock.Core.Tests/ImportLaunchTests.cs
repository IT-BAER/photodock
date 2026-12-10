using Photodock.Core.Import;

namespace Photodock.Core.Tests;

public sealed class ImportLaunchTests
{
    [Fact]
    public void Phone_id_survives_the_command_line()
    {
        const string id = "samsung|SM-A566B|0123 abc";
        var commandLine = $"\"C:\\Program Files\\Photodock\\Photodock.exe\" {ImportLaunch.Argument(id)}";

        Assert.Equal(id, ImportLaunch.PhoneId(commandLine));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Photodock.exe")]
    [InlineData("Photodock.exe --import-from")]
    [InlineData("Photodock.exe --import-from not-hex")]
    public void Missing_or_broken_argument_gives_no_phone(string commandLine)
    {
        Assert.Null(ImportLaunch.PhoneId(commandLine));
    }
}
