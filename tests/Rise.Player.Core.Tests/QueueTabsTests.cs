using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Rise.App.Player.Tests;

[TestClass]
public class QueueTabsTests
{
    [TestMethod]
    [DataRow(null, "UpNext,History,Album")]
    [DataRow("", "UpNext,History,Album")]
    [DataRow("Album,UpNext,History", "Album,UpNext,History")]
    [DataRow("Album", "Album,UpNext,History")]
    [DataRow("History,Played,2,History", "History,UpNext,Album")]
    public void Parse_KeepsTheSavedOrderAndEveryTabOnce(string? saved, string expected) =>
        Assert.AreEqual(expected, QueueTabs.Format(QueueTabs.Parse(saved)));
}
