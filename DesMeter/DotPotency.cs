using System;
using System.Collections.Generic;

namespace DesMeter;

internal static class DotPotency
{
    internal static readonly Dictionary<string, int> ByStatus = new(StringComparer.OrdinalIgnoreCase)
    {

        ["Combust"] = 50,
        ["Combust II"] = 60,
        ["Combust III"] = 70,

        ["Venomous Bite"] = 15,
        ["Windbite"] = 20,
        ["Caustic Bite"] = 20,
        ["Stormbite"] = 25,

        ["Thunder"] = 45,
        ["Thunder II"] = 30,
        ["Thunder III"] = 50,
        ["Thunder IV"] = 35,
        ["High Thunder"] = 60,
        ["High Thunder II"] = 40,

        ["Song of Torment"] = 50,
        ["Feather Rain"] = 40,
        ["Incendiary Burns"] = 50,
        ["Nightbloom"] = 75,
        ["Dropsy"] = 20,
        ["Bad Breath"] = 20,
        ["Begrimed"] = 10,
        ["Mortal Flame"] = 40,
        ["Breath of Magic"] = 120,

        ["Chaos Thrust"] = 40,
        ["Chaotic Spring"] = 45,

        ["Bow Shock"] = 60,
        ["Sonic Break"] = 120,

        ["Bioblaster"] = 50,

        ["Circle of Scorn"] = 30,

        ["Eukrasian Dosis"] = 40,
        ["Eukrasian Dosis II"] = 60,
        ["Eukrasian Dosis III"] = 85,
        ["Eukrasian Dyskrasia"] = 40,

        ["Higanbana"] = 50,

        ["Bio"] = 20,
        ["Bio II"] = 40,
        ["Biolysis"] = 85,
        ["Baneful Impaction"] = 140,

        ["Aero"] = 30,
        ["Aero II"] = 50,
        ["Dia"] = 85,
    };

    internal static readonly Dictionary<string, int> MaxTicks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Combust"] = 10, ["Combust II"] = 10, ["Combust III"] = 10,
        ["Venomous Bite"] = 15, ["Windbite"] = 15, ["Caustic Bite"] = 15, ["Stormbite"] = 15,
        ["Thunder"] = 8, ["Thunder II"] = 6, ["Thunder III"] = 9, ["Thunder IV"] = 7, ["High Thunder"] = 10, ["High Thunder II"] = 8,
        ["Song of Torment"] = 10, ["Feather Rain"] = 2, ["Incendiary Burns"] = 5, ["Nightbloom"] = 20, ["Dropsy"] = 4, ["Bad Breath"] = 5, ["Begrimed"] = 3, ["Breath of Magic"] = 20,
        ["Chaos Thrust"] = 8, ["Chaotic Spring"] = 8,
        ["Bow Shock"] = 5, ["Sonic Break"] = 5,
        ["Bioblaster"] = 5,
        ["Circle of Scorn"] = 5,
        ["Eukrasian Dosis"] = 10, ["Eukrasian Dosis II"] = 10, ["Eukrasian Dosis III"] = 10, ["Eukrasian Dyskrasia"] = 10,
        ["Higanbana"] = 20,
        ["Bio"] = 10, ["Bio II"] = 10, ["Biolysis"] = 10, ["Baneful Impaction"] = 5,
        ["Aero"] = 10, ["Aero II"] = 10, ["Dia"] = 10,
    };
}
