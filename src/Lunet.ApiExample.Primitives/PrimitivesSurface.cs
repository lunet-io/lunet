namespace Lunet.ApiExample;

/// <summary>
/// Represents an immutable 2D point in the shared <see cref="Lunet.ApiExample"/> namespace.
/// </summary>
/// <param name="X">The horizontal coordinate.</param>
/// <param name="Y">The vertical coordinate.</param>
public readonly record struct ApiPoint(double X, double Y)
{
    /// <summary>
    /// Gets the origin point at (0, 0).
    /// </summary>
    public static ApiPoint Zero => new(0, 0);

    /// <summary>
    /// Translates the point by the specified delta.
    /// </summary>
    public ApiPoint Offset(double dx, double dy) => new(X + dx, Y + dy);
}

/// <summary>
/// Represents an RGBA color value.
/// </summary>
public readonly struct ApiColor
{
    /// <summary>
    /// Initializes a new instance of <see cref="ApiColor"/>.
    /// </summary>
    public ApiColor(byte r, byte g, byte b, byte a = 255)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    /// <summary>Gets the red channel.</summary>
    public byte R { get; }

    /// <summary>Gets the green channel.</summary>
    public byte G { get; }

    /// <summary>Gets the blue channel.</summary>
    public byte B { get; }

    /// <summary>Gets the alpha channel.</summary>
    public byte A { get; }
}
