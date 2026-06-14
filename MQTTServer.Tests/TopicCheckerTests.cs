using MQTTServer.Services;
using Xunit;

namespace MQTTServer.Tests
{
    public class TopicCheckerTests
    {
        [Theory]
        [InlineData("a/b/c", "a/b/c")]
        [InlineData("sensors/temperature", "sensors/temperature")]
        public void ExactMatch_Allows(string allowed, string topic)
        {
            Assert.True(TopicChecker.Regex(allowed, topic));
        }

        [Theory]
        [InlineData("a/b/c", "a/b/d")]
        [InlineData("sensors/temperature", "sensors/humidity")]
        public void DifferentTopic_Denies(string allowed, string topic)
        {
            Assert.False(TopicChecker.Regex(allowed, topic));
        }

        [Theory]
        [InlineData("a/+/c", "a/b/c")]
        [InlineData("a/+/c", "a/xyz/c")]
        [InlineData("sensors/+/value", "sensors/door/value")]
        public void SingleLevelWildcard_Allows(string allowed, string topic)
        {
            Assert.True(TopicChecker.Regex(allowed, topic));
        }

        [Theory]
        [InlineData("a/+/c", "a/b/x/c")]
        public void SingleLevelWildcard_DoesNotSpanLevels(string allowed, string topic)
        {
            Assert.False(TopicChecker.Regex(allowed, topic));
        }

        [Theory]
        [InlineData("a/#", "a/b")]
        [InlineData("a/#", "a/b/c/d")]
        [InlineData("#", "anything/at/all")]
        public void MultiLevelWildcard_Allows(string allowed, string topic)
        {
            Assert.True(TopicChecker.Regex(allowed, topic));
        }

        [Theory]
        [InlineData("a/#", "a#a/b")]
        public void MoreThanOneHashInTopic_Denies(string allowed, string topic)
        {
            Assert.False(TopicChecker.Regex(allowed, topic));
        }

        [Theory]
        [InlineData("#/b", "a#/b")]
        public void NonTerminalHashInTopic_Denies(string allowed, string topic)
        {
            // The candidate topic contains a '#' that is not the final character.
            Assert.False(TopicChecker.Regex(allowed, topic));
        }
    }
}
