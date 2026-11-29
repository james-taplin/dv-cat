using UnityEngine;

namespace DVCat
{
    // 0.9.3: sounds of the cat's own. Everything else it says answers something (a call, arriving,
    // falling behind, a shut door, food, contentment). This adds a few reasons of its own: the player
    // coming back, waking up, the train setting off or stopping, and now and then just chatting.
    // All of it needs the player within earshot and leaves a quiet gap after the cat last spoke.
    public sealed partial class OwnedCatBody
    {
        internal const float ChatterNear = 8f, ChatterGap = 25f;
        internal static float NoticeChance = .7f, WakeChance = .5f, RideChance = .5f;
        internal static float IdleChatterMin = 70f, IdleChatterMax = 200f;
        float chatterClock, lastSpokeAt = -1000, idleChatterIn = -1, awayFor, restFor, carStoppedFor, carMovingFor;

        // 0 = only answers and needs, 1 = normal, 2 = twice as chatty.
        static float Chattiness => Main.Settings.CatChattiness < .01f ? 0 : Mathf.Min(2, Main.Settings.CatChattiness);
        bool Roll(float chance) => Chattiness > 0 && Random.value < Mathf.Min(1, chance * Chattiness);
        static float NextIdleChatter() => Random.Range(IdleChatterMin, IdleChatterMax);

        void TickChatter(float dt)
        {
            chatterClock += dt;
            float separation = Separation;
            bool near = separation < ChatterNear, awake = actions.Pose < CatPose.SideLie;

            // The player back after a while away (a call has its own greeting).
            if (separation > ChatterNear) awayFor += dt; // out of earshot
            else if (separation < 5f)
            {
                if (awayFor > 20f && !intent.called && Roll(NoticeChance)) Chatter(CatSound.Hello, "noticed the player back");
                awayFor = 0;
            }

            // Waking from a proper rest.
            if (!awake) restFor += dt;
            else
            {
                if (restFor > 20f && near && Roll(WakeChance)) Chatter(CatSound.Hello, "woke up");
                restFor = 0;
            }

            // Riding: the train setting off after a stand, or stopping after a run.
            var car = support?.car; float speed = car ? Mathf.Abs(car.GetForwardSpeed()) : 0;
            if (!car) carStoppedFor = carMovingFor = 0;
            else if (speed < .1f)
            {
                if (carMovingFor > 15f && near && Roll(RideChance)) Chatter(CatSound.Answer, "train stopped");
                carMovingFor = 0; carStoppedFor += dt;
            }
            else if (speed > 2f)
            {
                if (carStoppedFor > 10f && near && Roll(RideChance)) Chatter(CatSound.Answer, "train set off");
                carStoppedFor = 0; carMovingFor += dt;
            }

            // Now and then, while awake and near, just talking.
            if (idleChatterIn < 0) idleChatterIn = NextIdleChatter();
            if (awake && near && Chattiness > 0 && (idleChatterIn -= dt * Chattiness) <= 0)
            {
                idleChatterIn = NextIdleChatter();
                Chatter(Random.value < .75f ? CatSound.Answer : CatSound.Hello, "chatting");
            }
        }

        internal float IdleChatterIn => idleChatterIn;

        void Chatter(CatSound sound, string why)
        {
            if (sayPending) return;
            if (chatterClock - lastSpokeAt < ChatterGap) { Journal("VOICE held " + sound + " (" + why + "): spoke " + (chatterClock - lastSpokeAt).ToString("F0") + " s ago"); return; }
            QueueSay(sound, Random.Range(.1f, .4f), 4f, why);
        }
    }
}
