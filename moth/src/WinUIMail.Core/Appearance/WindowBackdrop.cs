namespace WinUIMail.Core.Appearance;

/// <summary>What Moth's windows are drawn on. Stored by number and listed in Settings in this order: don't renumber.</summary>
public enum WindowBackdrop
{
    /// <summary>A light tint from the desktop picture. The default.</summary>
    Mica = 0,

    /// <summary>Mica with a stronger tint.</summary>
    MicaAlt = 1,

    /// <summary>See-through: a blur of whatever is behind the window.</summary>
    Acrylic = 2,

    /// <summary>One plain color.</summary>
    Solid = 3,
}
