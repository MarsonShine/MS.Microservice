using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MS.Microservice.Infrastructure.Telemetry;
using MS.Microservice.Infrastructure.Telemetry.Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace MS.Microservice.Infrastructure.Tests.Telemetry;

public sealed class TelemetryResourceConfigurationTests
{
    [Fact]
    public void RepeatedRegistrationExportsEachSignalOnce()
    {
        var name = Guid.NewGuid().ToString();
        var activityName = "sample-" + Guid.NewGuid();
        var metricName = "metric-" + Guid.NewGuid();
        var services = new ServiceCollection();
        var configuration = CreateConfiguration(new()
        {
            ["OpenTelemetry:ActivitySourceName"] = name,
            ["OpenTelemetry:OtlpExporterEnabled"] = "true"
        });
        services.AddMsOpenTelemetry(configuration);
        services.AddMsOpenTelemetry(configuration);
        var spanBytes = Encoding.UTF8.GetBytes(activityName);
        var metricBytes = Encoding.UTF8.GetBytes(metricName);
        var spanRequests = 0;
        var metricRequests = 0;
        services.ConfigureAll<MetricReaderOptions>(options =>
            options.PeriodicExportingMetricReaderOptions.ExportIntervalMilliseconds = int.MaxValue);
        services.ConfigureAll<OtlpExporterOptions>(options =>
        {
            options.Endpoint = new Uri("http://collector.test");
            options.Protocol = OtlpExportProtocol.HttpProtobuf;
            options.ExportProcessorType = ExportProcessorType.Simple;
            options.HttpClientFactory = () => new HttpClient(new OtlpHandler(body =>
            {
                if (body.AsSpan().IndexOf(spanBytes) >= 0)
                {
                    Interlocked.Increment(ref spanRequests);
                }
                if (body.AsSpan().IndexOf(metricBytes) >= 0)
                {
                    Interlocked.Increment(ref metricRequests);
                }
            }));
        });
        using var provider = services.BuildServiceProvider();
        var tracer = provider.GetRequiredService<TracerProvider>();
        var metrics = provider.GetRequiredService<MeterProvider>();
        var tracing = provider.GetRequiredService<PlatformTracing>();
        using (var operation = tracing.StartActivity(activityName, ActivityKind.Internal, null, null))
        {
            Assert.NotNull(operation);
        }
        Assert.True(tracer.ForceFlush(5_000));
        using var meter = new Meter(PlatformMetrics.MeterName);
        meter.CreateCounter<int>(metricName).Add(1);
        Assert.True(metrics.ForceFlush(5_000));
        Assert.Equal((1, 1), (spanRequests, metricRequests));
    }

    private sealed class OtlpHandler(Action<byte[]> capture) : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content!.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
            capture(body);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Send(request, cancellationToken));
    }

    [Fact]
    public void RepeatedRegistrationDefersCreatingTheActivitySource()
    {
        var name = Guid.NewGuid().ToString();
        var configuration = CreateConfiguration(new()
        {
            ["OpenTelemetry:ActivitySourceName"] = name
        });
        var services = new ServiceCollection();
        services.AddMsOpenTelemetry(configuration);
        services.AddMsOpenTelemetry(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Equal(0, CountSources(name));
        var first = provider.GetRequiredService<PlatformTracing>();
        Assert.Same(first, provider.GetRequiredService<PlatformTracing>());
        Assert.Equal(1, CountSources(name));
    }

    [Fact]
    public void RepeatedRegistrationKeepsTheFirstModuleConfiguration()
    {
        var services = new ServiceCollection();
        var firstName = Guid.NewGuid().ToString();
        services.AddMsOpenTelemetry(CreateConfiguration(new()
        {
            ["OpenTelemetry:ActivitySourceName"] = firstName
        }));
        services.AddMsOpenTelemetry(CreateConfiguration(new()
        {
            ["OpenTelemetry:ActivitySourceName"] = Guid.NewGuid().ToString(),
            ["OpenTelemetry:ConsoleExporterEnabled"] = "true"
        }));
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<TelemetryResourceOptions>>().Value;
        Assert.Equal(firstName, options.ActivitySourceName);
        Assert.False(options.ConsoleExporterEnabled);
    }

    [Fact]
    public void EachRootProviderOwnsAndReleasesItsOwnActivitySource()
    {
        var name = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddMsOpenTelemetry(CreateConfiguration(new()
        {
            ["OpenTelemetry:ActivitySourceName"] = name
        }));
        using (var second = services.BuildServiceProvider())
        {
            var secondTracing = second.GetRequiredService<PlatformTracing>();
            using (var first = services.BuildServiceProvider())
            {
                Assert.NotSame(secondTracing, first.GetRequiredService<PlatformTracing>());
                Assert.Equal(2, CountSources(name));
            }
            Assert.Equal(1, CountSources(name));
        }
        Assert.Equal(0, CountSources(name));
    }

    [Fact]
    public void ExistingTracingRegistrationDoesNotCreateAnUnusedSource()
    {
        var name = Guid.NewGuid().ToString();
        using var hostTracing = new PlatformTracing(name);
        var services = new ServiceCollection();
        services.AddSingleton(hostTracing);
        services.AddMsOpenTelemetry(CreateConfiguration(new()
        {
            ["OpenTelemetry:ActivitySourceName"] = name
        }));
        using (var provider = services.BuildServiceProvider())
        {
            Assert.Same(hostTracing, provider.GetRequiredService<PlatformTracing>());
            Assert.Equal(1, CountSources(name));
        }
        Assert.Equal(1, CountSources(name));
    }

    private static int CountSources(string name)
    {
        var count = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source =>
            {
                if (source.Name == name)
                {
                    Interlocked.Increment(ref count);
                }
                return false;
            }
        };
        ActivitySource.AddActivityListener(listener);
        return count;
    }

    [Fact]
    public void AddMsOpenTelemetry_BindsResourceIdentityFromConfiguration()
    {
        var configuration = CreateConfiguration(new Dictionary<string, string?>
        {
            ["OpenTelemetry:ServiceName"] = "orders-api",
            ["OpenTelemetry:ServiceNamespace"] = "platform",
            ["OpenTelemetry:ServiceVersion"] = "2.3.4",
            ["OpenTelemetry:ServiceInstanceId"] = "node-7",
            ["OpenTelemetry:EnvironmentName"] = "Staging",
            ["OpenTelemetry:ActivitySourceName"] = "platform.orders"
        });
        var services = new ServiceCollection();

        services.AddMsOpenTelemetry(configuration);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<TelemetryResourceOptions>>().Value;
        Assert.Equal("orders-api", options.ServiceName);
        Assert.Equal("platform", options.ServiceNamespace);
        Assert.Equal("2.3.4", options.ServiceVersion);
        Assert.Equal("node-7", options.ServiceInstanceId);
        Assert.Equal("Staging", options.EnvironmentName);
        Assert.Equal("platform.orders", options.ActivitySourceName);
    }

    [Theory]
    [InlineData("OpenTelemetry:ServiceName")]
    [InlineData("OpenTelemetry:ServiceVersion")]
    [InlineData("OpenTelemetry:EnvironmentName")]
    [InlineData("OpenTelemetry:ActivitySourceName")]
    public void AddMsOpenTelemetry_MissingRequiredIdentity_Throws(string key)
    {
        var values = ValidValues();
        values[key] = " ";
        var services = new ServiceCollection();

        var action = () => services.AddMsOpenTelemetry(CreateConfiguration(values));

        Assert.Throws<OptionsValidationException>(action);
    }

    [Theory]
    [InlineData("MS.Microservice.Messaging")]
    [InlineData("Wolverine")]
    [InlineData("MS.Microservice.AI")]
    [InlineData("Npgsql")]
    public void DefaultPipelineCollectsComponentSourcesWithoutImplicitExporters(string source)
    {
        var services = new ServiceCollection();
        services.AddMsOpenTelemetry(CreateConfiguration(ValidValues()));
        using var provider = services.BuildServiceProvider();
        using var tracer = provider.GetRequiredService<OpenTelemetry.Trace.TracerProvider>();
        using var activitySource = new System.Diagnostics.ActivitySource(source);
        using var activity = activitySource.StartActivity("component-operation");
        Assert.NotNull(activity);
        var options = provider.GetRequiredService<IOptions<TelemetryResourceOptions>>().Value;
        Assert.False(options.ConsoleExporterEnabled);
        Assert.False(options.OtlpExporterEnabled);
    }
    private static Dictionary<string, string?> ValidValues() => new()
    {
        ["OpenTelemetry:ServiceName"] = "service",
        ["OpenTelemetry:ServiceVersion"] = "1.0.0",
        ["OpenTelemetry:EnvironmentName"] = "Test",
        ["OpenTelemetry:ActivitySourceName"] = "service"
    };

    private static IConfiguration CreateConfiguration(Dictionary<string, string?> values)
        => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
