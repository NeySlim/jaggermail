using System;
using System.Collections.Generic;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Wino.Core.Domain.Interfaces;

namespace Wino.Services;

public class WinoLogger : IWinoLogger
{
    private const string DiagnosticIdLogProperty = "DiagnosticId";

    private readonly LoggingLevelSwitch _levelSwitch = new LoggingLevelSwitch();
    private readonly IPreferencesService _preferencesService;

    public WinoLogger(IPreferencesService preferencesService)
    {
        _preferencesService = preferencesService;

        RefreshLoggingLevel();
    }

    public void RefreshLoggingLevel()
    {
#if DEBUG
        _levelSwitch.MinimumLevel = Serilog.Events.LogEventLevel.Debug;
#else
        _levelSwitch.MinimumLevel = _preferencesService.IsLoggingEnabled ? Serilog.Events.LogEventLevel.Information : Serilog.Events.LogEventLevel.Fatal;
#endif
    }

    public void SetupLogger(string fullLogFilePath)
    {
        Log.Logger = new LoggerConfiguration()
                    .MinimumLevel.ControlledBy(_levelSwitch)
                    .WriteTo.File(fullLogFilePath, retainedFileCountLimit: 3, rollOnFileSizeLimit: true, rollingInterval: RollingInterval.Day)
                    .WriteTo.Debug()
                    .Enrich.FromLogContext()
                    .Enrich.With(new DiagnosticIdEnricher(_preferencesService))
                    .CreateLogger();
    }

    public void LogDraftUpdateFailure(System.Guid accountId, System.Guid messageId)
        => Log.Warning("Draft update failed for account {AccountId}, message {MessageId}.", accountId, messageId);

    public void CaptureException(Exception exception, string operationName = null, Dictionary<string, string> properties = null)
    {
        if (exception == null) return;

        Log.Error(exception, "{Operation} failed. {@Properties}", operationName ?? "Operation", properties);
    }

    private sealed class DiagnosticIdEnricher(IPreferencesService preferencesService) : ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
        {
            var diagnosticId = preferencesService.DiagnosticId;

            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(DiagnosticIdLogProperty, diagnosticId));
        }
    }
}
