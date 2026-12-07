using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LiteEntitySystem.Tests;

[TestClass]
public class LocalWorldTests
{
    [TestMethod]
    public async Task ReplicatesAndReconcilesUnderGC() =>
        Console.WriteLine(await LocalWorldScenario.Run());
}
