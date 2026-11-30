using Microsoft.Extensions.Logging;
using NLog.Config;
using NLog.Extensions.Logging;
using NLog.Targets;
using MS.Microservice.Logging.NLog.LayoutRenderers;

namespace MS.Microservice.Logging.NLog;

internal static class NLogConfigurationFactory
{
    // A targetless final rule discards only the levels it matches, before ordinary routing.
    private static readonly LoggingRule MinimumLevelFilter = new() { LoggerNamePattern = "*", Final = true };
    private static global::NLog.LogLevel _minimumLevel = global::NLog.LogLevel.Trace;
    private static global::NLog.LogLevel? _previousThreshold;

    static NLogConfigurationFactory()
    {
        global::NLog.LogManager.LogFactory.ConfigurationChanged += (_, change) =>
        {
            if (change.ActivatedConfiguration is not { } next)
            {
                MinimumLevelFilter.DisableLoggingForLevels(global::NLog.LogLevel.Trace, global::NLog.LogLevel.Fatal);
                ReleaseXmlThreshold();
                _minimumLevel = global::NLog.LogLevel.Trace;
            }
            else if (_minimumLevel > global::NLog.LogLevel.Trace)
            {
                ApplyXmlThreshold(next);
                if (!next.LoggingRules.Contains(MinimumLevelFilter))
                {
                    next.LoggingRules.Insert(0, MinimumLevelFilter);
                    global::NLog.LogManager.ReconfigExistingLoggers();
                }
            }
        };
    }

    public static void Configure(MsNLogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        NLogProviderState.NetworkAddress = options.NetworkAddress;

        RegisterLayoutRenderers();

        ReleaseXmlThreshold();
        LoggingConfiguration? configuration;
        try
        {
            configuration = LoadConfiguration(options);
        }
        catch
        {
            // Parsing did not replace the active configuration. Keep its established floor.
            ApplyXmlThreshold(global::NLog.LogManager.Configuration);
            throw;
        }
        var active = configuration ?? global::NLog.LogManager.Configuration;
        ApplyMinimumLevel(active, options.MinimumLevel);
        if (configuration is not null)
        {
            global::NLog.LogManager.Configuration = configuration;
        }
        else if (active is not null)
        {
            global::NLog.LogManager.ReconfigExistingLoggers();
        }
    }

    private static void RegisterLayoutRenderers()
    {
        global::NLog.SetupBuilderExtensions.SetupExtensions(global::NLog.LogManager.Setup(), extensions =>
        {
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "RequestDuration", typeof(RequestDurationLayoutRenderer));
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "year", typeof(YearLayoutRenderer));
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "month", typeof(MonthLayoutRenderer));
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "hours", typeof(HoursLayoutRenderer));
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "NetAddress", typeof(NetAddressLayoutRenderer));
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "requestId", typeof(RequestIdLayoutRenderer));
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "platformId", typeof(PlatformIdLayoutRenderer));
            global::NLog.SetupExtensionsBuilderExtensions.RegisterLayoutRenderer(extensions, "userflag", typeof(UserFlagLayoutRenderer));
        });
    }

    private static LoggingConfiguration? LoadConfiguration(MsNLogOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.ConfigurationFilePath))
        {
            var path = Path.IsPathRooted(options.ConfigurationFilePath)
                ? options.ConfigurationFilePath : Path.Combine(AppContext.BaseDirectory, options.ConfigurationFilePath);
            if (File.Exists(path))
            {
                return new XmlLoggingConfiguration(path);
            }
        }
        return options.UseFallbackConfigurationWhenFileMissing ? BuildFallbackConfiguration(options.MinimumLevel) : null;
    }

    private static LoggingConfiguration BuildFallbackConfiguration(Microsoft.Extensions.Logging.LogLevel? minimumLevel)
    {
        var configuration = new LoggingConfiguration();
        var consoleTarget = new ConsoleTarget("console")
        {
            DetectConsoleAvailable = true,
            Layout = "${longdate} | ${uppercase:${level}} | ${logger} | rid=${requestId} pid=${platformId} uflag=${userflag} | dur=${RequestDuration} | msg=${message} ${onexception:inner=${exception:format=ToString}}",
        };

        configuration.AddTarget(consoleTarget);
        var fallbackLevel = minimumLevel.HasValue ? global::NLog.LogLevel.Trace : global::NLog.LogLevel.Info;
        configuration.AddRule(fallbackLevel, global::NLog.LogLevel.Fatal, consoleTarget);
        return configuration;
    }

    private static void ApplyMinimumLevel(LoggingConfiguration? configuration, Microsoft.Extensions.Logging.LogLevel? minimumLevel)
    {
        configuration?.LoggingRules.Remove(MinimumLevelFilter);
        MinimumLevelFilter.DisableLoggingForLevels(global::NLog.LogLevel.Trace, global::NLog.LogLevel.Fatal);
        _minimumLevel = minimumLevel.HasValue ? ToNLogLevel(minimumLevel.Value) : global::NLog.LogLevel.Trace;
        if (_minimumLevel > global::NLog.LogLevel.Trace)
        {
            MinimumLevelFilter.EnableLoggingForLevels(global::NLog.LogLevel.Trace,
                global::NLog.LogLevel.FromOrdinal(_minimumLevel.Ordinal - 1));
            configuration?.LoggingRules.Insert(0, MinimumLevelFilter);
            ApplyXmlThreshold(configuration);
        }
    }

    private static void ApplyXmlThreshold(LoggingConfiguration? configuration)
    {
        // The XML loader activates a fresh rule list before it raises ConfigurationChanged.
        if (configuration is XmlLoggingConfiguration && global::NLog.LogManager.GlobalThreshold < _minimumLevel)
        {
            _previousThreshold = global::NLog.LogManager.GlobalThreshold;
            global::NLog.LogManager.GlobalThreshold = _minimumLevel;
        }
    }

    private static void ReleaseXmlThreshold()
    {
        if (_previousThreshold is not null && global::NLog.LogManager.GlobalThreshold == _minimumLevel)
        {
            global::NLog.LogManager.GlobalThreshold = _previousThreshold;
        }
        _previousThreshold = null;
    }

    private static global::NLog.LogLevel ToNLogLevel(Microsoft.Extensions.Logging.LogLevel logLevel) => logLevel switch
    {
        Microsoft.Extensions.Logging.LogLevel.Trace => global::NLog.LogLevel.Trace,
        Microsoft.Extensions.Logging.LogLevel.Debug => global::NLog.LogLevel.Debug,
        Microsoft.Extensions.Logging.LogLevel.Information => global::NLog.LogLevel.Info,
        Microsoft.Extensions.Logging.LogLevel.Warning => global::NLog.LogLevel.Warn,
        Microsoft.Extensions.Logging.LogLevel.Error => global::NLog.LogLevel.Error,
        Microsoft.Extensions.Logging.LogLevel.Critical => global::NLog.LogLevel.Fatal,
        Microsoft.Extensions.Logging.LogLevel.None => global::NLog.LogLevel.Off,
        _ => global::NLog.LogLevel.Info,
    };
}
