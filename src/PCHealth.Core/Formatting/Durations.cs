using System.Globalization;

namespace PCHealth.Core.Formatting;

public static class Durations
{
    /// <summary>"3,246 hours (about 4.5 months of running time)".</summary>
    public static string PowerOnHours(long hours)
    {
        var c = CultureInfo.CurrentCulture;
        string h = hours.ToString("N0", c) + (hours == 1 ? " hour" : " hours");
        double days = hours / 24.0;
        string approx = days switch
        {
            < 1 => "",
            < 60 => $"about {Math.Round(days).ToString("0", c)} days",
            < 365 => $"about {(days / 30.44).ToString("0.#", c)} months",
            _ => $"about {(days / 365.25).ToString("0.#", c)} years",
        };
        return approx.Length == 0 ? h : $"{h} ({approx} of running time)";
    }
}
