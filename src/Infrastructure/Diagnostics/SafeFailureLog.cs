using System;
using System.Net.Http;
using Serilog;
using Serilog.Events;

namespace NowPlaying.Infrastructure.Diagnostics
{
    internal static class SafeFailureLog
    {
        internal static void Write(LogEventLevel level, string operation, Exception ex)
        {
            Exception cause = ex.GetBaseException();
            Log.Write(level, "{Operation} failed ({ExceptionType}, HRESULT {HResult:X8}, HTTP {StatusCode}){NewLine:l}{StackTrace:l}",
                operation, ex.GetType().FullName, cause.HResult,
                (ex as HttpRequestException)?.StatusCode ?? (cause as HttpRequestException)?.StatusCode,
                Environment.NewLine, ex.StackTrace);
        }
    }
}
