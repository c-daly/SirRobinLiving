using System;
using System.Linq;
using NUnit.Framework;
using SirRobin.Viewer.Observability;

namespace SirRobin.Viewer.Tests
{
    public sealed class NavigationHistoryTests
    {
        [Test]
        public void OpenBuildsBreadcrumbsInDrillDownOrder()
        {
            var history = new NavigationHistory();

            history.Open("population");
            history.Open("birth:2");
            history.Open("creature:7");

            CollectionAssert.AreEqual(
                new[] { "population", "birth:2", "creature:7" },
                history.Breadcrumbs);
            Assert.AreEqual("creature:7", history.CurrentRecordId);
        }

        [Test]
        public void BackAndForwardNavigateOneImmutableBranch()
        {
            var history = new NavigationHistory();
            history.Open("population");
            history.Open("birth:2");
            history.Open("creature:7");
            var exposedBreadcrumbs = history.Breadcrumbs;

            Assert.AreEqual("birth:2", history.Back());
            Assert.AreEqual("population", history.Back());
            Assert.IsNull(history.Back());
            Assert.AreEqual("birth:2", history.Forward());
            Assert.AreEqual("creature:7", history.Forward());
            Assert.IsNull(history.Forward());
            Assert.IsFalse(exposedBreadcrumbs is string[]);
            CollectionAssert.AreEqual(
                new[] { "population", "birth:2", "creature:7" },
                exposedBreadcrumbs);
        }

        [Test]
        public void OpeningAfterBackReplacesForwardBranch()
        {
            var history = new NavigationHistory();
            history.Open("population");
            history.Open("birth:2");
            history.Open("creature:7");
            history.Back();

            history.Open("creature:9");

            CollectionAssert.AreEqual(
                new[] { "population", "birth:2", "creature:9" },
                history.Breadcrumbs);
            Assert.IsNull(history.Forward());
        }

        [Test]
        public void OpenRequiresNonEmptyIdButAllowsWhitespace()
        {
            var history = new NavigationHistory();
            Assert.Throws<ArgumentException>(() => history.Open(""));
            history.Open(" ");
            Assert.AreEqual(" ", history.CurrentRecordId);
        }
    }
}
