using Rebalancer.Core.Logging;
using System.Globalization;

namespace Rebalancer.IntegrationTests.ZooKeeper.Helpers;

public class TestOutputLogger : IRebalancerLogger
{
    private static readonly object LockObj = new();

    public void SetMinimumLevel(LogLevel logLevel)
    {
    }

    public void Debug(string clientId, string text)
    {
        lock (LockObj)
        {
            Console.Write(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)} : DEBUG : {clientId} : {text}\r\n"
            );
        }
    }

    public void Info(string clientId, string text)
    {
        lock (LockObj)
        {
            Console.Write(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)} : INFO : {clientId} : {text}\r\n"
            );
        }
    }

    public void Warn(string clientId, string text)
    {
        lock (LockObj)
        {
            Console.Write(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)} : WARN : {clientId} : {text}\r\n"
            );
        }
    }

    public void Error(string clientId, string text)
    {
        lock (LockObj)
        {
            Console.Write(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)} : ERROR : {clientId} : {text}\r\n"
            );
        }
    }

    public void Error(string clientId, Exception ex)
    {
        lock (LockObj)
        {
            Console.Write(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)} : ERROR : {clientId} : {ex}\r\n"
            );
        }
    }

    public void Error(string clientId, string text, Exception ex)
    {
        lock (LockObj)
        {
            Console.Write(
                $"{DateTime.Now.ToString("HH:mm:ss,fff", CultureInfo.InvariantCulture)} : ERROR : {clientId} : {text} : {ex}\r\n"
            );
        }
    }
}
