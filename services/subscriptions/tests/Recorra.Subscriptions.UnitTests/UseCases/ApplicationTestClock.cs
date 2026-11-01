using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Time.Testing;

namespace Recorra.Subscriptions.UnitTests.UseCases;
internal static class ApplicationTestClock
{
    /// <summary>01/11/2026 02:00 UTC = 31/10/2026 23:00 em São Paulo.</summary>
    public static readonly DateTimeOffset UtcNow = new(2026, 11, 1, 2, 0, 0, TimeSpan.Zero);

    public static FakeTimeProvider Create() => new(UtcNow);
}