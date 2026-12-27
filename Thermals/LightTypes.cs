namespace FileExplorer.Thermals;

// LN-12, LN-16 (docs/LENOVO.md): what the light drawing (LightMap) and the effect dialog (LightEffectDialog) share between the
// Keyboard lights window and the Lights page.

/// One light: its number (a key code or a lamp), its place in the drawing's own units, its label and its turn in degrees.
internal sealed record LightSpot(int Id, double X, double Y, double Width, double Height, string Label = null, double Angle = 0);

/// How many colours an effect takes: none, one, a list the user can add to, or exactly the kind's Count.
internal enum LightColours { None, One, Several, Exactly }

/// One effect type as the dialog offers it. Directions are choices of (id, name), empty when it has none; Whole: it always takes every
/// light; Random: its colours can be left to the device; Boost: it has the Stronger colours switch (LN-14);
/// Brightness: its highest level, 0 when it has none to choose (AMB-28), and Dimmest its lowest.
/// AMB-45: Speeds: the number of its speeds, 0 for the three words; Count: how many colours it takes at most, Least at least;
/// Leds: how many LEDs get a colour each, 0 when they do not.
internal sealed record LightEffectKind(string Id, string Name, LightColours Colours, bool Speed = false, (string Id, string Name)[] Directions = null, bool Random = false, bool Whole = false, bool Boost = false, int Brightness = 0,
    int Speeds = 0, int Count = 0, int Least = 1, int Leds = 0, int Dimmest = 1)
{
    /// How many speeds there are to choose from.
    internal int Steps => !Speed ? 0 : Speeds > 0 ? Speeds : 3;
    internal int MostColours => Colours switch { LightColours.None => 0, LightColours.One => 1, LightColours.Exactly => Count > 0 ? Count : 2, _ => Count > 0 ? Count : 8 };
    internal int LeastColours => Colours == LightColours.Several ? Math.Clamp(Least, 0, MostColours) : MostColours;
}

/// What was chosen: Speed 0 (none) or 1 to the kind's Steps, Direction one of the kind's ids or null, colours as RRGGBB; Leds: a colour for each LED, or null.
internal sealed record LightEffectChoice(string Type, int Speed, string Direction, string[] Colours, bool Random, bool Boost, int Brightness = 0, string[] Leds = null);

/// AMB-59: what an effect is chosen for: the whole light or one of its zones, with what it can show and shows now.
internal sealed record LightEffectPart(string Name, LightEffectKind[] Kinds, LightEffectChoice Now, LightLeds Leds = null);

/// AMB-45: a light's LEDs for choosing a colour for each: where they are, what they are called and what they show now (RRGGBB). The number of
/// a spot is the LED's place in the list.
internal sealed record LightLeds(LightSpot[] Spots, string[] Names, string[] Now);
