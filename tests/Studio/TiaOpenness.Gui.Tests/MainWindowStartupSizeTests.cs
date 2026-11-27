using Xunit;

namespace TiaOpenness.Gui.Tests;

public sealed class MainWindowStartupSizeTests
{
    [Theory]
    [InlineData(1024, 768, 1024, 736)]
    [InlineData(1920, 1040, 1360, 812)]
    [InlineData(800, 600, 1024, 640)]
    public void Startup_size_fits_the_work_area_within_window_limits(double width, double height, double expectedWidth, double expectedHeight)
    {
        Assert.Equal(expectedWidth, MainWindow.ClampStartupDimension(1360, 1024, width));
        Assert.Equal(expectedHeight, MainWindow.ClampStartupDimension(812, 640, height));
    }
}
