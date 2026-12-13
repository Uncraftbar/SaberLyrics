using UnityEngine;

namespace SaberLyrics.UI
{
    /// <summary>Damped spring, stepped in small slices so frame hitches don't make it explode.</summary>
    internal struct Spring
    {
        public float Value;
        public float Velocity;

        public void Snap(float value)
        {
            Value = value;
            Velocity = 0f;
        }

        public void Step(float target, float dt, float stiffness, float damping)
        {
            if (dt <= 0f) return;
            int steps = Mathf.Clamp(Mathf.CeilToInt(dt / 0.005f), 1, 60);
            float h = dt / steps;
            for (int i = 0; i < steps; i++)
            {
                float accel = stiffness * (target - Value) - damping * Velocity;
                Velocity += accel * h;
                Value += Velocity * h;
            }
        }
    }

    internal static class Anim
    {
        /// <summary>Frame-rate independent exponential approach.</summary>
        public static float Approach(float current, float target, float rate, float dt)
        {
            if (dt <= 0f) return current;
            return target + (current - target) * Mathf.Exp(-rate * dt);
        }

        public static float SmoothStep01(float x)
        {
            x = Mathf.Clamp01(x);
            return x * x * (3f - 2f * x);
        }

        public static float EaseOutCubic(float x)
        {
            x = Mathf.Clamp01(x);
            float i = 1f - x;
            return 1f - i * i * i;
        }
    }
}
