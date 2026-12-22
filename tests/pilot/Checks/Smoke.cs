public class Smoke
{
    [Xunit.Fact]
    public void ComputesSummary() => Xunit.Assert.Equal(3, OrnekKent.Summary.Total(2));
}
