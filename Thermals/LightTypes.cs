namespace FileExplorer.Thermals;

// LN-12, LN-16 (docs/LENOVO.md): what the light drawing (LightMap) and the effect dialog (LightEffectDialog) share between the
// Keyboard lights window and the Lights page.

/// One light: its number (a key code or a lamp), its place in the drawing's own units, its label and its turn in degrees.
internal sealed record LightSpot(int Id, double X, double Y, double Width, double Height, string Label = null, double Angle = 0);

/// How many colours an effect takes: none, one, a list the user can add to, or exactly two.
internal enum LightColours { None, One, Several, Two }

/// One effect type as the dialog offers it. Directions are choices of (id, name), empty when it has none; Whole: it always takes every
/// light; Random: its colours can be left to the device; Boost: it has the Stronger colours switch (LN-14);
/// Brightness: its highest level, 0 when it has none to choose (AMB-28).
internal sealed record LightEffectKind(string Id, string Name, LightColours Colours, bool Speed = false, (string Id, string Name)[] Directions = null, bool Random = false, bool Whole = false, bool Boost = false, int Brightness = 0);

/// What was chosen: Speed 0 (none) to 3, Direction one of the kind's ids or null, colours as RRGGBB.
internal sealed record LightEffectChoice(string Type, int Speed, string Direction, string[] Colours, bool Random, bool Boost, int Brightness = 0);
