using NUnit.Framework;
using UnityEngine;

namespace WorkshopDemo.Tests
{
    public sealed class PlayerControllerTests
    {
        [Test]
        public void ComputeVelocity_StraightInput_UsesSpeed()
        {
            var v = PlayerController.ComputeVelocity(new Vector2(0f, 1f), 6f);
            Assert.That(v.z, Is.EqualTo(6f).Within(1e-4f));
            Assert.That(v.x, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void ComputeVelocity_Diagonal_IsNotFaster()
        {
            var v = PlayerController.ComputeVelocity(new Vector2(1f, 1f), 6f);
            Assert.That(v.magnitude, Is.EqualTo(6f).Within(1e-4f));
        }

        [Test]
        public void ComputeVelocity_NoInput_IsZero()
        {
            Assert.That(PlayerController.ComputeVelocity(Vector2.zero, 6f), Is.EqualTo(Vector3.zero));
        }
    }
}
