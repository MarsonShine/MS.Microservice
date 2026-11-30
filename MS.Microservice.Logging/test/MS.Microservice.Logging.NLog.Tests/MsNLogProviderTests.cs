using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MS.Microservice.Logging.Core;
using NLog.Config;
using NLog.Targets;
using Xunit;

using System.IO;

namespace MS.Microservice.Logging.NLog.Tests;

public sealed class MsNLogProviderTests : IDisposable
{
    [Fact]
    public void ConfigureMsNLog_ShouldCreateFallbackConfiguration_WhenConfigFileIsMissing()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.ConfigureMsNLog(options =>
        {
            options.ConfigurationFilePath = "missing.nlog.config";
            options.UseFallbackConfigurationWhenFileMissing = true;
        });

        using var host = builder.Build();

        global::NLog.LogManager.Configuration.Should().NotBeNull();
        global::NLog.LogManager.Configuration!.AllTargets.Should().ContainSingle(target => target.Name == "console");
    }

    [Fact]
    public void ConfigureMsNLog_ShouldLoadSampleConfig_WithAspNetRequestRenderers()
    {
        var sampleConfigPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..", "..",
            "src", "MS.Microservice.Logging.NLog", "nlog.sample.config"));

        var builder = Host.CreateApplicationBuilder();
        builder.ConfigureMsNLog(options =>
        {
            options.ConfigurationFilePath = sampleConfigPath;
            options.UseFallbackConfigurationWhenFileMissing = false;
        });

        using var host = builder.Build();

        global::NLog.LogManager.Configuration.Should().NotBeNull();
        global::NLog.LogManager.Configuration!.AllTargets.Select(target => target.Name)
            .Should().Contain(["console", "file"]);
        global::NLog.LogManager.Configuration.LoggingRules.Count.Should().BeGreaterThanOrEqualTo(2);
        var framework = global::NLog.LogManager.GetLogger("Microsoft.Example");
        Assert.False(framework.IsInfoEnabled);
        Assert.True(framework.IsWarnEnabled);
    }

    [Fact]
    public void MinimumLevelPreservesXmlTargetLevelsAndFinalRules()
    {
        var configPath = Path.GetTempFileName();
        try
        {
            File.WriteAllText(configPath, """
                <nlog xmlns="http://www.nlog-project.org/schemas/NLog.xsd" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                  <targets>
                    <target name="alerts" xsi:type="Memory" layout="${message}" />
                    <target name="ordinary" xsi:type="Memory" layout="${message}" />
                  </targets>
                  <rules>
                    <logger name="Framework.*" maxlevel="Info" final="true" />
                    <logger name="*" levels="Error" writeTo="alerts" />
                    <logger name="*" minlevel="Trace" writeTo="ordinary" />
                  </rules>
                </nlog>
                """);
            var builder = Host.CreateApplicationBuilder();
            builder.ConfigureMsNLog(options => options.ConfigurationFilePath = configPath);
            builder.ConfigureMsNLog(options =>
            {
                options.ConfigurationFilePath = "";
                options.UseFallbackConfigurationWhenFileMissing = false;
            });
            using var host = builder.Build();
            var loggers = host.Services.GetRequiredService<ILoggerFactory>();
            VerifyRouting(["app error", "framework error"]);
            File.WriteAllText(configPath, File.ReadAllText(configPath).Replace("levels=\"Error\"", "levels=\"Warn\"", StringComparison.Ordinal));
            global::NLog.LogManager.Configuration = global::NLog.LogManager.Configuration!.Reload();
            VerifyRouting(["app warning"]);

            void VerifyRouting(string[] alerts)
            {
                var app = loggers.CreateLogger("App.Worker");
                var framework = loggers.CreateLogger("Framework.Storage");
                global::NLog.LogManager.GetLogger("App.Native").Debug("native debug");
                app.LogInformation("app info");
                app.LogWarning("app warning");
                app.LogError("app error");
                framework.LogInformation("framework info");
                framework.LogError("framework error");
                global::NLog.LogManager.Flush();

                var config = global::NLog.LogManager.Configuration!;
                Assert.Equal(4, config.LoggingRules.Count);
                Assert.Equal(alerts, config.FindTargetByName<MemoryTarget>("alerts")!.Logs);
                Assert.Equal(["app info", "app warning", "app error", "framework error"], config.FindTargetByName<MemoryTarget>("ordinary")!.Logs);
            }
        }
        finally
        {
            File.Delete(configPath);
        }
    }

    [Fact]
    public void ConfigureMsNLog_ShouldRenderAmbientRequestContextIntoLayoutRenderers()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.ConfigureMsNLog(options =>
        {
            options.ConfigurationFilePath = "missing.nlog.config";
            options.UseFallbackConfigurationWhenFileMissing = true;
        });

        using var host = builder.Build();
        var logger = host.Services.GetRequiredService<ILogger<MsNLogProviderTests>>();

        var memoryTarget = new MemoryTarget("memory")
        {
            Layout = "rid=${requestId}|pid=${platformId}|uflag=${userflag}|dur=${RequestDuration}|msg=${message}",
        };

        var configuration = new LoggingConfiguration();
        configuration.AddTarget(memoryTarget);
        configuration.LoggingRules.Add(new LoggingRule("*", global::NLog.LogLevel.Info, memoryTarget));
        global::NLog.LogManager.Configuration = configuration;
        global::NLog.LogManager.ReconfigExistingLoggers();

        using (RequestLogScope.Push(new RequestLogContext
        {
            RequestId = "req-001",
            PlatformId = "platform-a",
            UserFlag = "u-flag",
            ElapsedMilliseconds = 64,
        }))
        {
            logger.LogInformation("hello nlog");
        }

        using (RequestLogScope.Push(new RequestLogContext { RequestId = " ", UserFlag = "next" }))
        {
            logger.LogInformation("partial");
        }

        logger.LogInformation("after scope");
        global::NLog.LogManager.Flush();

        memoryTarget.Logs.Should().Equal(
            "rid=req-001|pid=platform-a|uflag=u-flag|dur=64ms|msg=hello nlog",
            "rid=|pid=|uflag=next|dur=|msg=partial",
            "rid=|pid=|uflag=|dur=|msg=after scope");
    }

    [Theory]
    [InlineData(Microsoft.Extensions.Logging.LogLevel.None, false, false)]
    [InlineData(Microsoft.Extensions.Logging.LogLevel.Debug, true, true)]
    [InlineData(null, false, true)]
    public void FallbackHonorsTheNativeMinimumLevel(Microsoft.Extensions.Logging.LogLevel? minimum, bool debug, bool fatal)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.ConfigureMsNLog(options =>
        {
            options.ConfigurationFilePath = "missing.nlog.config";
            options.UseFallbackConfigurationWhenFileMissing = true;
            options.MinimumLevel = minimum;
        });

        using var host = builder.Build();
        var native = global::NLog.LogManager.GetLogger("App.Native");
        Assert.Equal(debug, native.IsDebugEnabled);
        Assert.Equal(fatal, native.IsFatalEnabled);
    }

    [Fact]
    public void ConfigureMsNLog_HostBuilderOverload_ShouldLogWithAmbientRequestContext()
    {
        using var host = Host.CreateDefaultBuilder()
            .ConfigureMsNLog(options =>
            {
                options.ConfigurationFilePath = "missing.nlog.config";
                options.UseFallbackConfigurationWhenFileMissing = true;
                options.MinimumLevel = Microsoft.Extensions.Logging.LogLevel.Information;
            })
            .Build();

        host.Services.GetServices<IHostedService>()
            .Should().Contain(service => service.GetType().Name == "NLogHostedService");

        var logger = host.Services.GetRequiredService<ILogger<MsNLogProviderTests>>();
        var memoryTarget = new MemoryTarget("memory")
        {
            Layout = "rid=${requestId}|msg=${message}",
        };

        var configuration = new LoggingConfiguration();
        configuration.AddTarget(memoryTarget);
        configuration.LoggingRules.Add(new LoggingRule("*", global::NLog.LogLevel.Info, memoryTarget));
        global::NLog.LogManager.Configuration = configuration;
        global::NLog.LogManager.ReconfigExistingLoggers();

        using (RequestLogScope.Push(new RequestLogContext
        {
            RequestId = "req-host",
        }))
        {
            logger.LogInformation("hello host builder");
        }

        global::NLog.LogManager.Flush();

        memoryTarget.Logs.Should().ContainSingle("rid=req-host|msg=hello host builder");
    }

    public void Dispose()
    {
        global::NLog.LogManager.Configuration = null;
        global::NLog.LogManager.Shutdown();
    }
}
