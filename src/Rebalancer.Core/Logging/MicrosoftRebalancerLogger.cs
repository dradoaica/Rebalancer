using Microsoft.Extensions.Logging;
using System;
using System.Globalization;

namespace Rebalancer.Core.Logging;

/// <summary>Temporary hack</summary>
public class MicrosoftRebalancerLogger : IRebalancerLogger
{
    private readonly ILogger? logger;
    private LogLevel minimumLevel;

    public MicrosoftRebalancerLogger(ILogger? logger)
    {
        this.logger = logger;
        minimumLevel = LogLevel.DEBUG;
    }

    public MicrosoftRebalancerLogger(ILogger? logger, LogLevel logLevel)
    {
        this.logger = logger;
        minimumLevel = logLevel;
    }

    public void Error(string clientId, string text)
    {
        if ((int)minimumLevel <= 3)
        {
            logger?.LogError(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)}: ERROR : {clientId} : {text}"
            );
        }
    }

    public void Error(string clientId, Exception ex)
    {
        if ((int)minimumLevel <= 3)
        {
            logger?.LogError(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)}: ERROR : {clientId} : {ex}"
            );
        }
    }

    public void Error(string clientId, string text, Exception ex)
    {
        if ((int)minimumLevel <= 3)
        {
            logger?.LogError(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)}: ERROR : {clientId} : {text} : {ex}"
            );
        }
    }

    public void Warn(string clientId, string text)
    {
        if ((int)minimumLevel <= 2)
        {
            logger?.LogWarning(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)}: WARN : {clientId} : {text}"
            );
        }
    }

    public void Info(string clientId, string text)
    {
        if ((int)minimumLevel <= 1)
        {
            logger?.LogInformation(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)}: INFO  : {clientId} : {text}"
            );
        }
    }

    public void Debug(string clientId, string text)
    {
        if (minimumLevel == 0)
        {
            logger?.LogDebug(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)}: DEBUG : {clientId} : {text}"
            );
        }
    }

    public void SetMinimumLevel(LogLevel logLevel) => minimumLevel = logLevel;
}
