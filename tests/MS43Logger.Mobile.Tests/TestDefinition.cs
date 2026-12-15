namespace MS43Logger.Mobile.Tests;

internal static class TestDefinition
{
    /// <summary>The reference XDF's path from MS43_XDF; without it, <see cref="Load"/> takes the copy a lab build carries.</summary>
    public static string? Path => Environment.GetEnvironmentVariable("MS43_XDF") is { Length: > 0 } path ? path : null;
    public static bool Available => Path is not null || MobileDefinition.Bundled() is not null;
    public static Core.Tuning.XdfDefinition Load() => Path is { } path ? MobileDefinition.Load(path) : FunController.LoadBundledXdf();
}

public sealed class XdfFactAttribute : FactAttribute
{
    public XdfFactAttribute()
    {
        if (!TestDefinition.Available) Skip = "Set MS43_XDF to the reference XDF.";
    }
}

public sealed class XdfTheoryAttribute : TheoryAttribute
{
    public XdfTheoryAttribute()
    {
        if (!TestDefinition.Available) Skip = "Set MS43_XDF to the reference XDF.";
    }
}

public sealed class DefinitionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3631991)]
    [InlineData(3631992)]
    [InlineData(3631993)]
    public void InvalidInputIsRejectedBeforeParsing(int size)
    {
        using var source = new MemoryStream(new byte[size]);
        Assert.Throws<InvalidDataException>(() => MobileDefinition.ReadVerified(source));
    }
}
