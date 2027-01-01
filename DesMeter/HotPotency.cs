using System;
using System.Collections.Generic;

namespace DesMeter;

internal static class HotPotency
{
    internal static readonly Dictionary<string, int> ByStatus = new(StringComparer.OrdinalIgnoreCase)
    {

        ["Knight's Benediction"] = 250,

        ["Equilibrium"] = 200,
        ["Shake It Off (Over Time)"] = 100,
        ["Primeval Impulse"] = 400,

        ["Aurora"] = 300,

        ["Regen"] = 250,
        ["Medica II"] = 150,
        ["Medica III"] = 175,
        ["Asylum"] = 100,
        ["Divine Aura"] = 200,
        ["Divine Caress"] = 200,

        ["Whispering Dawn"] = 80,
        ["Angel's Whisper"] = 80,
        ["Angels' Whisper"] = 80,
        ["Sacred Soil"] = 100,
        ["Fey Union"] = 300,
        ["Seraphism"] = 100,

        ["Aspected Benefic"] = 250,
        ["Aspected Helios"] = 150,
        ["Helios Conjunction"] = 175,
        ["Wheel of Fortune"] = 100,
        ["Opposition"] = 100,
        ["The Ewer"] = 200,

        ["Physis"] = 100,
        ["Physis II"] = 130,
        ["Kerakeia"] = 100,

        ["Angel's Snack"] = 200,
        ["Spick-and-Span"] = 50,

        ["Earth's Resolve"] = 100,

        ["Tengentsu's Foresight"] = 200,

        ["Crest of Time Returned"] = 50,

        ["Improvisation"] = 100,

        ["Undying Flame"] = 200,
        ["Everlasting Flight"] = 100,
    };

    internal static readonly Dictionary<string, int> MaxTicks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Knight's Benediction"] = 4,
        ["Equilibrium"] = 5, ["Shake It Off (Over Time)"] = 5, ["Primeval Impulse"] = 5,
        ["Aurora"] = 6,
        ["Regen"] = 6, ["Medica II"] = 5, ["Medica III"] = 5, ["Asylum"] = 8, ["Divine Aura"] = 5, ["Divine Caress"] = 5,
        ["Whispering Dawn"] = 7, ["Angel's Whisper"] = 7, ["Angels' Whisper"] = 7, ["Sacred Soil"] = 5, ["Fey Union"] = 20, ["Seraphism"] = 7,
        ["Aspected Benefic"] = 5, ["Aspected Helios"] = 5, ["Helios Conjunction"] = 5, ["Wheel of Fortune"] = 5, ["Opposition"] = 5, ["The Ewer"] = 5,
        ["Physis"] = 5, ["Physis II"] = 5, ["Kerakeia"] = 5,
        ["Angel's Snack"] = 5, ["Spick-and-Span"] = 5,
        ["Earth's Resolve"] = 5,
        ["Tengentsu's Foresight"] = 3,
        ["Crest of Time Returned"] = 5,
        ["Improvisation"] = 5,
        ["Undying Flame"] = 5, ["Everlasting Flight"] = 7,
    };
}
