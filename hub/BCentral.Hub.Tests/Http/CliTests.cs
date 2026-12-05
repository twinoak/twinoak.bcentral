using BCentral.Hub.Auth;
using Xunit;

namespace BCentral.Hub.Tests.Http;

// The CLI's new commands: hash-password and box add.
public sealed class CliTests : IDisposable
{
    private readonly TempStore temp = new();

    public void Dispose()
    {
        temp.Dispose();
    }

    [Fact]
    public void Hash_password_reads_stdin_and_prints_a_hash_that_verifies()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["hash-password"], stdout, stderr, new StringReader("korrekt-hest-batteri-7\n"));
        Assert.Equal(0, code);
        var hash = stdout.ToString().Trim();
        Assert.StartsWith("pbkdf2-sha256$600000$", hash, StringComparison.Ordinal);
        Assert.True(Passwords.Verify("korrekt-hest-batteri-7", hash));

        var tooShort = Cli.Run(["--hash-password", "short"], new StringWriter(), stderr, new StringReader(""));
        Assert.Equal(1, tooShort);
    }

    [Fact]
    public void Box_add_prints_a_pairing_code_for_the_home_association()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = Cli.Run(["box", "add", "gvf", "--data", temp.Directory, "--contract", Fixtures.ContractDirectory], stdout, stderr, new StringReader(""));
        Assert.Equal(0, code);
        var pairing = stdout.ToString().Trim();
        Assert.Matches("^[A-Z2-7]{16}$", pairing);
        Assert.Contains("box 'gvf'", stderr.ToString(), StringComparison.Ordinal);
        var row = Assert.Single(temp.Store.RecentInvitations(DateTimeOffset.UtcNow));
        Assert.Equal(Roles.Hub, row.Role);
        Assert.Equal("gvf", row.Name);
        Assert.Equal(pairing, row.Code);

        var badName = Cli.Run(["box", "add", "Not Valid", "--data", temp.Directory], new StringWriter(), new StringWriter(), new StringReader(""));
        Assert.Equal(1, badName);
    }

    [Fact]
    public void Help_and_unknown_commands()
    {
        var stdout = new StringWriter();
        Assert.Equal(0, Cli.Run(["--help"], stdout, new StringWriter(), new StringReader("")));
        Assert.Contains("hash-password", stdout.ToString(), StringComparison.Ordinal);
        Assert.Equal(2, Cli.Run(["frobnicate"], new StringWriter(), new StringWriter(), new StringReader("")));
    }
}
