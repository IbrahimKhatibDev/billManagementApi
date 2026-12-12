using Amazon.Runtime;
using Amazon.S3;
using BillsMinimalApi.Photos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;

namespace BillsMinimalApi.UnitTests;

public sealed class PhotoStorageSetupTests : IDisposable
{
    private readonly string _tempRoot;

    public PhotoStorageSetupTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"bills-setup-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private sealed class FakeHostEnvironment(string environmentName, string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "BillsMinimalApi";
        public string ContentRootPath { get; set; } = contentRootPath;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static IConfiguration BuildConfig(Dictionary<string, string?> values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

    private ServiceProvider BuildProvider(
        Dictionary<string, string?> configValues,
        Dictionary<string, string?> envValues,
        string environmentName = "Production")
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPhotoStorage(
            BuildConfig(configValues),
            new FakeHostEnvironment(environmentName, _tempRoot),
            name => envValues.TryGetValue(name, out var value) ? value : null);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task AddPhotoStorage_wires_local_r2_ignores_icfg_secrets_and_fails_fast_on_invalid_config()
    {
        // (a) Omitted config defaults to LocalFileReceiptPhotoStore resolved against ContentRootPath.
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>(),
                new Dictionary<string, string?>());

            var store = provider.GetRequiredService<IReceiptPhotoStore>();
            Assert.IsType<LocalFileReceiptPhotoStore>(store);
            Assert.NotNull(provider.GetService<TimeProvider>());
            var signal = provider.GetRequiredService<PhotoDeletionSignal>();
            signal.Notify();
            await signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            var key = PhotoStorageKeys.NewKey();
            await store.PutAsync(key, new byte[] { 1, 2, 3 }, "image/webp", CancellationToken.None);
            var expectedPath = Path.Combine(_tempRoot, "data", "receipt-photos", key.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(expectedPath));
        }

        // (b) Provider = "R2" and "s3" (case-insensitive) + valid config + env credentials -> S3ReceiptPhotoStore + R2 config.
        foreach (var providerName in new[] { "R2", "r2", "S3", "s3" })
        {
            var configValues = new Dictionary<string, string?>
            {
                ["PhotoStorage:Provider"] = providerName,
                ["PhotoStorage:Endpoint"] = "https://acct.r2.cloudflarestorage.com",
                ["PhotoStorage:Bucket"] = "receipts",
            };
            var envValues = new Dictionary<string, string?>
            {
                [PhotoStorageOptions.AccessKeyVariable] = "test-access-key",
                [PhotoStorageOptions.SecretKeyVariable] = "test-secret-key",
            };

            using var provider = BuildProvider(configValues, envValues);

            var store = provider.GetRequiredService<IReceiptPhotoStore>();
            Assert.IsType<S3ReceiptPhotoStore>(store);
            Assert.NotNull(provider.GetService<IAmazonS3>());

            var options = new PhotoStorageOptions
            {
                Provider = providerName,
                Endpoint = "https://acct.r2.cloudflarestorage.com",
                Bucket = "receipts",
            };
            var s3Config = PhotoStorageSetup.BuildS3Config(options);
            Assert.Equal("https://acct.r2.cloudflarestorage.com/", s3Config.ServiceURL);
            Assert.Equal("auto", s3Config.AuthenticationRegion);
            Assert.True(s3Config.ForcePathStyle);
            Assert.Equal(RequestChecksumCalculation.WHEN_REQUIRED, s3Config.RequestChecksumCalculation);
            Assert.Equal(ResponseChecksumValidation.WHEN_REQUIRED, s3Config.ResponseChecksumValidation);
            Assert.Equal(TimeSpan.FromSeconds(30), s3Config.Timeout);
        }

        // (c) Placing R2_ACCESS_KEY_ID / R2_SECRET_ACCESS_KEY in IConfiguration while env is empty throws InvalidOperationException.
        {
            var services = new ServiceCollection();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddPhotoStorage(
                    BuildConfig(new Dictionary<string, string?>
                    {
                        ["PhotoStorage:Provider"] = "R2",
                        ["PhotoStorage:Endpoint"] = "https://acct.r2.cloudflarestorage.com",
                        ["PhotoStorage:Bucket"] = "receipts",
                        ["PhotoStorage:R2_ACCESS_KEY_ID"] = "config-key-must-be-ignored",
                        ["PhotoStorage:R2_SECRET_ACCESS_KEY"] = "config-secret-must-be-ignored",
                        [PhotoStorageOptions.AccessKeyVariable] = "config-key-must-be-ignored",
                        [PhotoStorageOptions.SecretKeyVariable] = "config-secret-must-be-ignored",
                    }),
                    new FakeHostEnvironment(Environments.Production, _tempRoot),
                    _ => null));
        }

        // (d) Unknown/blank Provider, missing Bucket, missing/invalid Endpoint, or http:// when !IsDevelopment() throw InvalidOperationException.
        foreach (var badProvider in new[] { "Azure", "", "   " })
        {
            var services = new ServiceCollection();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddPhotoStorage(
                    BuildConfig(new Dictionary<string, string?> { ["PhotoStorage:Provider"] = badProvider }),
                    new FakeHostEnvironment(Environments.Production, _tempRoot),
                    _ => null));
        }

        var fullEnv = new Dictionary<string, string?>
        {
            [PhotoStorageOptions.AccessKeyVariable] = "test-access-key",
            [PhotoStorageOptions.SecretKeyVariable] = "test-secret-key",
        };
        string? LookupEnv(string name) => fullEnv.TryGetValue(name, out var value) ? value : null;

        // Missing Bucket
        {
            var services = new ServiceCollection();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddPhotoStorage(
                    BuildConfig(new Dictionary<string, string?>
                    {
                        ["PhotoStorage:Provider"] = "R2",
                        ["PhotoStorage:Endpoint"] = "https://acct.r2.cloudflarestorage.com",
                        ["PhotoStorage:Bucket"] = "   ",
                    }),
                    new FakeHostEnvironment(Environments.Production, _tempRoot),
                    LookupEnv));
        }

        // Missing or invalid Endpoint, and http:// in Production
        foreach (var badEndpoint in new[] { "", "   ", "not-a-uri", "ftp://acct.r2.cloudflarestorage.com", "http://localhost:9000" })
        {
            var services = new ServiceCollection();
            Assert.Throws<InvalidOperationException>(() =>
                services.AddPhotoStorage(
                    BuildConfig(new Dictionary<string, string?>
                    {
                        ["PhotoStorage:Provider"] = "R2",
                        ["PhotoStorage:Endpoint"] = badEndpoint,
                        ["PhotoStorage:Bucket"] = "receipts",
                    }),
                    new FakeHostEnvironment(Environments.Production, _tempRoot),
                    LookupEnv));
        }

        // (e) http://localhost:9000 is allowed when IsDevelopment() == true.
        {
            using var provider = BuildProvider(
                new Dictionary<string, string?>
                {
                    ["PhotoStorage:Provider"] = "S3",
                    ["PhotoStorage:Endpoint"] = "http://localhost:9000",
                    ["PhotoStorage:Bucket"] = "receipts",
                },
                fullEnv,
                Environments.Development);

            var store = provider.GetRequiredService<IReceiptPhotoStore>();
            Assert.IsType<S3ReceiptPhotoStore>(store);
        }
    }
}
