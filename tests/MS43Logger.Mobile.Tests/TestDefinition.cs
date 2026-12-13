namespace MS43Logger.Mobile.Tests;

internal static class TestDefinition
{
    public static string? Path => Environment.GetEnvironmentVariable("MS43_XDF");
    public static Core.Tuning.XdfDefinition Load() => MobileDefinition.Load(Path!);
}

public sealed class XdfFactAttribute : FactAttribute
{
    public XdfFactAttribute()
    {
        if (string.IsNullOrEmpty(TestDefinition.Path)) Skip = "Set MS43_XDF to the reference XDF.";
    }
}

public sealed class XdfTheoryAttribute : TheoryAttribute
{
    public XdfTheoryAttribute()
    {
        if (string.IsNullOrEmpty(TestDefinition.Path)) Skip = "Set MS43_XDF to the reference XDF.";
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
