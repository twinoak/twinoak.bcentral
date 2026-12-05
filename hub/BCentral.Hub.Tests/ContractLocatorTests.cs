using BCentral.Hub.Core.Config;
using Xunit;

namespace BCentral.Hub.Tests;

public sealed class ContractLocatorTests
{
    [Fact]
    public void Finds_the_repositorys_contract_directory_from_the_test_assembly()
    {
        var directory = ContractLocator.Resolve(null);
        Assert.True(File.Exists(Path.Combine(directory, "journal.schema.json")));
        Assert.True(File.Exists(Path.Combine(directory, "examples", "walkthrough.json")));
        Assert.Equal("contract", Path.GetFileName(directory));
    }

    [Fact]
    public void A_configured_directory_without_the_schema_is_an_error()
    {
        Assert.Throws<FileNotFoundException>(() => ContractLocator.Resolve(Path.GetTempPath()));
        Assert.Equal(Fixtures.ContractDirectory, ContractLocator.Resolve(Fixtures.ContractDirectory));
    }
}
