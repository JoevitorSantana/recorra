using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Recorra.BuildingBlocks.Application.Time;


public static class TimeProviderExtensions
{
    /// <summary>Fuso de negócio da plataforma (Brasil não tem horário de verão desde 2019).</summary>
    public static readonly TimeZoneInfo BusinessTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    /// <summary>A data de "hoje" no fuso de negócio, e não em UTC.</summary>
    public static DateOnly GetBusinessToday(this TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        var localNow = TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), BusinessTimeZone);
        return DateOnly.FromDateTime(localNow.DateTime);
    }
}