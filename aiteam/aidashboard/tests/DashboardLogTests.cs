using AiDashboard;

namespace AiDashboard.Tests;

public class DashboardLogTests
{
    [Fact]
    public void Format_PrefixesProgramTag()
    {
        Assert.Equal("[aidashboard] msg", DashboardLog.Format("msg"));
    }
}
