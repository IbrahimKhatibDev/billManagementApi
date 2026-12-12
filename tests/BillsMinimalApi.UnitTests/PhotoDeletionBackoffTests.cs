using BillsMinimalApi.Photos;

namespace BillsMinimalApi.UnitTests;

public sealed class PhotoDeletionBackoffTests
{
    [Fact]
    public void ComputeDelay_doubles_from_30s_and_caps_at_one_hour()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), PhotoDeletionBackoff.ComputeDelay(-1));
        Assert.Equal(TimeSpan.FromSeconds(30), PhotoDeletionBackoff.ComputeDelay(0));
        Assert.Equal(TimeSpan.FromSeconds(30), PhotoDeletionBackoff.ComputeDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(60), PhotoDeletionBackoff.ComputeDelay(2));
        Assert.Equal(TimeSpan.FromSeconds(120), PhotoDeletionBackoff.ComputeDelay(3));
        Assert.Equal(TimeSpan.FromSeconds(1920), PhotoDeletionBackoff.ComputeDelay(7));
        Assert.Equal(TimeSpan.FromSeconds(3600), PhotoDeletionBackoff.ComputeDelay(8));
        Assert.Equal(TimeSpan.FromSeconds(3600), PhotoDeletionBackoff.ComputeDelay(20));
    }
}
