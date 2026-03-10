using ImageDealer.Helpers;
using ImageDealer.Tests.TestHelpers;

namespace ImageDealer.Tests;

public class KeycloakSecretsLoaderTests
{
    [Fact]
    public void Load_WhenFileExists_ReturnsUsernameAndPassword()
    {
        var (path, _) = CreateTempFile("""
            username: myuser
            password: mypass
            """);

        var result = KeycloakSecretsLoader.Load(path);

        Assert.Equal("myuser", result.Username);
        Assert.Equal("mypass", result.Password);
    }

    [Fact]
    public void Load_WhenFileMissing_ReturnsEmpty()
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "nonexistent.txt");

        var result = KeycloakSecretsLoader.Load(path);

        Assert.Equal(string.Empty, result.Username);
        Assert.Equal(string.Empty, result.Password);
    }

    [Fact]
    public void Load_WhenLinesOutOfOrder_ParsesCorrectly()
    {
        var (path, _) = CreateTempFile("""
            password: secret123
            username: admin
            """);

        var result = KeycloakSecretsLoader.Load(path);

        Assert.Equal("admin", result.Username);
        Assert.Equal("secret123", result.Password);
    }

    [Fact]
    public void Load_WhenValueHasColon_ParsesCorrectly()
    {
        var (path, _) = CreateTempFile("""
            username: user@domain.com
            password: pass:word:with:colons
            """);

        var result = KeycloakSecretsLoader.Load(path);

        Assert.Equal("user@domain.com", result.Username);
        Assert.Equal("pass:word:with:colons", result.Password);
    }

    [Fact]
    public void Load_WhenValueHasWhitespace_Trims()
    {
        var (path, _) = CreateTempFile("""
            username:   myuser  
            password:   mypass  
            """);

        var result = KeycloakSecretsLoader.Load(path);

        Assert.Equal("myuser", result.Username);
        Assert.Equal("mypass", result.Password);
    }

    [Fact]
    public void Load_WhenCaseInsensitive_MatchesUsernameAndPassword()
    {
        var (path, _) = CreateTempFile("""
            USERNAME: user
            PASSWORD: pass
            """);

        var result = KeycloakSecretsLoader.Load(path);

        Assert.Equal("user", result.Username);
        Assert.Equal("pass", result.Password);
    }

    [Fact]
    public void Load_WhenEmptyValue_ReturnsEmptyString()
    {
        var (path, _) = CreateTempFile("""
            username: 
            password: something
            """);

        var result = KeycloakSecretsLoader.Load(path);

        Assert.Equal(string.Empty, result.Username);
        Assert.Equal("something", result.Password);
    }

    private static (string path, string basePath) CreateTempFile(string content)
    {
        var basePath = ImageDealerTestConfig.CreateTempBasePath();
        Directory.CreateDirectory(basePath);
        var path = Path.Combine(basePath, "secrets.txt");
        File.WriteAllText(path, content);
        return (path, basePath);
    }
}
