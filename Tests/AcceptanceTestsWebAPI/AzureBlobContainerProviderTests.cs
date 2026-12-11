using AcceptanceTestsWebAPI.Services;
using Microsoft.Extensions.Options;

namespace Tests.AcceptanceTestsWebAPI;

public sealed class AzureBlobContainerProviderTests
{
    [Fact]
    public void GetContainerUsesConfiguredAccountNameAndKey()
    {
        var options = Options.Create(new DatabaseFetchOptions
        {
            StorageAccountName = "testaccount",
            StorageAccountKey = "dGVzdC1rZXk="
        });
        var provider = new AzureBlobContainerProvider(options);

        var container = provider.GetContainer("test-container");

        Assert.Equal(new Uri("https://testaccount.blob.core.windows.net/test-container"), container.Uri);
    }

    [Fact]
    public void GenerateUploadSasIsHttpsAndAllowsOnlyCreateAndWrite()
    {
        var options = Options.Create(new DatabaseFetchOptions
        {
            StorageAccountName = "testaccount",
            StorageAccountKey = "dGVzdC1rZXk="
        });
        var provider = new AzureBlobContainerProvider(options);

        Uri sasUri = provider.GenerateUploadSasUri("test-container", DateTimeOffset.UtcNow.AddMinutes(30));

        Assert.Equal("https", sasUri.Scheme);
        Assert.Contains("sp=cw", sasUri.Query, StringComparison.Ordinal);
        Assert.Contains("spr=https", sasUri.Query, StringComparison.Ordinal);
        Assert.Contains("sr=c", sasUri.Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "dGVzdC1rZXk=", "DatabaseFetch:StorageAccountName")]
    [InlineData("testaccount", "", "DatabaseFetch:StorageAccountKey")]
    public void GetContainerRequiresAccountNameAndKey(string accountName, string accountKey, string setting)
    {
        var options = Options.Create(new DatabaseFetchOptions
        {
            StorageAccountName = accountName,
            StorageAccountKey = accountKey
        });
        var provider = new AzureBlobContainerProvider(options);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => provider.GetContainer("test-container"));

        Assert.Contains(setting, exception.Message, StringComparison.Ordinal);
    }
}
