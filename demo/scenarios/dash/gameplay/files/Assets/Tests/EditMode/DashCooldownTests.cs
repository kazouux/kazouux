using NUnit.Framework;

namespace WorkshopDemo.Tests
{
    public sealed class DashCooldownTests
    {
        [Test]
        public void FirstDash_IsAvailable()
        {
            var cooldown = new DashCooldown(1f);
            Assert.IsTrue(cooldown.TryConsume(0f));
        }

        [Test]
        public void SecondDash_IsBlocked_UntilCooldownElapsed()
        {
            var cooldown = new DashCooldown(1f);
            Assert.IsTrue(cooldown.TryConsume(10f));
            Assert.IsFalse(cooldown.TryConsume(10.5f));
            Assert.That(cooldown.Remaining(10.5f), Is.EqualTo(0.5f).Within(1e-4f));
            Assert.IsTrue(cooldown.TryConsume(11f));
        }

        [Test]
        public void NewDuration_AppliesToNextDash()
        {
            var cooldown = new DashCooldown(1f);
            Assert.IsTrue(cooldown.TryConsume(0f));
            cooldown.Duration = 3f;
            Assert.IsTrue(cooldown.TryConsume(1f));
            Assert.IsFalse(cooldown.TryConsume(3.9f));
            Assert.IsTrue(cooldown.TryConsume(4f));
        }

        [Test]
        public void NegativeDuration_IsClampedToZero()
        {
            var cooldown = new DashCooldown(-2f);
            Assert.That(cooldown.Duration, Is.EqualTo(0f));
            Assert.IsTrue(cooldown.TryConsume(0f));
            Assert.IsTrue(cooldown.TryConsume(0f));
        }
    }
}
