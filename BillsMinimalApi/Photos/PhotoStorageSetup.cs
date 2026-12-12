using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BillsMinimalApi.Photos;

public static class PhotoStorageSetup
{
    public static IServiceCollection AddPhotoStorage(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment) =>
        services.AddPhotoStorage(configuration, environment, Environment.GetEnvironmentVariable);

    internal static IServiceCollection AddPhotoStorage(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        Func<string, string?> getEnvironmentVariable)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(getEnvironmentVariable);

        var section = configuration.GetSection(PhotoStorageOptions.SectionName);
        services.Configure<PhotoStorageOptions>(section);

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<PhotoDeletionSignal>();
        services.AddSingleton<PhotoDeletionProcessor>();
        services.AddHostedService<PhotoDeletionWorker>();

        var options = section.Get<PhotoStorageOptions>() ?? new PhotoStorageOptions();
        var provider = options.Provider?.Trim();

        var isLocal = string.Equals(provider, "Local", StringComparison.OrdinalIgnoreCase);
        var isR2 = string.Equals(provider, "R2", StringComparison.OrdinalIgnoreCase);
        var isS3 = string.Equals(provider, "S3", StringComparison.OrdinalIgnoreCase);

        if (!isLocal && !isR2 && !isS3)
        {
            throw new InvalidOperationException(
                $"Unknown photo storage provider '{options.Provider}'. Expected 'Local', 'R2', or 'S3'.");
        }

        if (isLocal)
        {
            if (string.IsNullOrWhiteSpace(options.LocalPath))
            {
                throw new InvalidOperationException(
                    "PhotoStorage:LocalPath must not be blank when Provider is 'Local'.");
            }

            var localPath = options.LocalPath.Trim();
            var rootDirectory = Path.IsPathRooted(localPath)
                ? localPath
                : Path.Combine(environment.ContentRootPath, localPath);

            services.AddSingleton<IReceiptPhotoStore>(_ => new LocalFileReceiptPhotoStore(rootDirectory));
            return services;
        }

        if (string.IsNullOrWhiteSpace(options.Bucket))
        {
            throw new InvalidOperationException(
                "PhotoStorage:Bucket must not be blank when using R2/S3 photo storage.");
        }

        if (string.IsNullOrWhiteSpace(options.Endpoint)
            || !Uri.TryCreate(options.Endpoint.Trim(), UriKind.Absolute, out var endpointUri))
        {
            throw new InvalidOperationException(
                "PhotoStorage:Endpoint must be a valid absolute URI when using R2/S3 photo storage.");
        }

        var schemeAllowed = environment.IsDevelopment()
            ? endpointUri.Scheme == Uri.UriSchemeHttps || endpointUri.Scheme == Uri.UriSchemeHttp
            : endpointUri.Scheme == Uri.UriSchemeHttps;

        if (!schemeAllowed)
        {
            throw new InvalidOperationException(
                "PhotoStorage:Endpoint must use HTTPS outside the Development environment.");
        }

        if (string.IsNullOrWhiteSpace(options.Region))
        {
            throw new InvalidOperationException(
                "PhotoStorage:Region must not be blank when using R2/S3 photo storage.");
        }

        // Environment variables only — never IConfiguration, so secrets cannot land in appsettings files.
        var accessKey = getEnvironmentVariable(PhotoStorageOptions.AccessKeyVariable);
        var secretKey = getEnvironmentVariable(PhotoStorageOptions.SecretKeyVariable);

        if (string.IsNullOrWhiteSpace(accessKey) || string.IsNullOrWhiteSpace(secretKey))
        {
            throw new InvalidOperationException(
                $"Missing required credentials: set environment variables '{PhotoStorageOptions.AccessKeyVariable}' and '{PhotoStorageOptions.SecretKeyVariable}'.");
        }

        var credentials = new BasicAWSCredentials(accessKey.Trim(), secretKey.Trim());
        var s3Config = BuildS3Config(options);
        var bucket = options.Bucket.Trim();

        services.AddSingleton<IAmazonS3>(_ => new AmazonS3Client(credentials, s3Config));
        services.AddSingleton<IReceiptPhotoStore>(sp => new S3ReceiptPhotoStore(
            sp.GetRequiredService<IAmazonS3>(),
            bucket));

        return services;
    }

    internal static AmazonS3Config BuildS3Config(PhotoStorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new AmazonS3Config
        {
            ServiceURL = options.Endpoint.Trim(),
            AuthenticationRegion = string.IsNullOrWhiteSpace(options.Region) ? "auto" : options.Region.Trim(),
            ForcePathStyle = options.ForcePathStyle,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            Timeout = TimeSpan.FromSeconds(30),
        };
    }
}
