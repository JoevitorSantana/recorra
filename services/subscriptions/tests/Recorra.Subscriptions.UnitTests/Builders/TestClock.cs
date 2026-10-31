using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.Subscriptions.UnitTests.Builders;

/// <summary>Relógio fixo dos testes: o domínio nunca lê o relógio real.</summary>
internal static class TestClock
{
    public static readonly DateTimeOffset Now = new(2026, 11, 1, 9, 0, 0, TimeSpan.FromHours(-3));

    public static DateOnly Today => DateOnly.FromDateTime(Now.Date);
}