using System.IO;
using NUnit.Framework;
using static PlanetMiner.Tests.BakedV2WorldTestUtility;

public sealed class GameDataPathTests
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase(" ")]
    [TestCase("relative/Profile")]
    public void InvalidProfileNeverFallsBackToTheOrdinaryDirectory(string path)
    {
        Assert.Throws<InvalidDataException>(() => GameDataPath.CheckProfile(path));
    }

    [Test]
    public void OnlyAnExistingNonRootDirectoryIsAccepted()
    {
        string path = NewProfilePath();
        Assert.Throws<InvalidDataException>(() => GameDataPath.CheckProfile(Path.GetPathRoot(path)));
        Assert.Throws<InvalidDataException>(() => GameDataPath.CheckProfile(path));
        Directory.CreateDirectory(path);
        try
        {
            Assert.AreEqual(path, GameDataPath.CheckProfile(path));
            var file = Path.Combine(path, "profile.txt");
            File.WriteAllText(file, "선택 파일이 아닌 폴더만 사용");
            Assert.Throws<InvalidDataException>(() => GameDataPath.CheckProfile(file));
            Assert.AreEqual("선택 파일이 아닌 폴더만 사용", File.ReadAllText(file));
        }
        finally
        {
            Directory.Delete(path, true);
        }
    }
}
