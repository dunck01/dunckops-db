using System;
using System.Linq;
using DunckOps.Domain.Exceptions;

namespace DunckOps.Application.Common.Helpers;

public static class DelayedStandbyLimits
{
    public const int MinDelaySeconds = 5 * 60;
    public const int MaxDelaySeconds = 24 * 60 * 60;
    public static readonly int[] AllowedDelaySeconds =
    [
        5 * 60,
        15 * 60,
        30 * 60,
        60 * 60,
        2 * 60 * 60,
        4 * 60 * 60,
        6 * 60 * 60,
        12 * 60 * 60,
        24 * 60 * 60
    ];

    public static void EnsureAllowed(int applyDelaySeconds)
    {
        if (!AllowedDelaySeconds.Contains(applyDelaySeconds))
        {
            throw new BusinessException(
                LocalizedText.Select("Escolha um atraso de 5, 15, 30 minutos, 1, 2, 4, 6, 12 ou 24 horas.", "Choose a delay of 5, 15, 30 minutes, 1, 2, 4, 6, 12 or 24 hours."),
                "delayed_standby.invalid_delay");
        }
    }

    public static string ToPostgresInterval(int applyDelaySeconds)
    {
        if (applyDelaySeconds % 3600 == 0)
        {
            return $"{applyDelaySeconds / 3600}h";
        }

        if (applyDelaySeconds % 60 == 0)
        {
            return $"{applyDelaySeconds / 60}min";
        }

        return $"{applyDelaySeconds}s";
    }

    public static string ToDisplay(int applyDelaySeconds)
    {
        if (applyDelaySeconds % 3600 == 0)
        {
            var hours = applyDelaySeconds / 3600;
            return hours == 1 ? LocalizedText.Select("1 hora", "1 hour") : LocalizedText.Select($"{hours} horas", $"{hours} hours");
        }

        var minutes = Math.Max(1, applyDelaySeconds / 60);
        return minutes == 1 ? LocalizedText.Select("1 minuto", "1 minute") : LocalizedText.Select($"{minutes} minutos", $"{minutes} minutes");
    }
}
