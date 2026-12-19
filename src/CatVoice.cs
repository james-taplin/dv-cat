using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Audio;
using Object = UnityEngine.Object;

namespace DVCat
{
    internal enum CatSound { Answer, Hello, Cry, Urgent, Eat, Lick, PurrAccent, QuietPurr, TouchPurr, TouchMew, Growl }

    // The approved recordings, decoded once and shared by every cat.
    internal sealed class CatVoiceBank : IDisposable
    {
        readonly List<AudioClip> all = new List<AudioClip>();
        readonly Dictionary<CatSound, List<AudioClip>> pools = new Dictionary<CatSound, List<AudioClip>>();
        readonly HashSet<AudioClip> calls = new HashSet<AudioClip>();
        readonly List<AudioClip> purrLoops = new List<AudioClip>();
        internal IReadOnlyList<AudioClip> All => all;
        internal AudioClip PurrLoop => purrLoops.Count > 0 ? purrLoops[0] : null;
        internal IReadOnlyList<AudioClip> PurrLoops => purrLoops;
        internal IReadOnlyList<AudioClip> Pool(CatSound sound) => pools.TryGetValue(sound, out var list) ? list : (IReadOnlyList<AudioClip>)new AudioClip[0];
        internal bool IsCall(AudioClip clip) => calls.Contains(clip);

        internal static CatVoiceBank Load(string modDirectory) => Build(Read(modDirectory));

        internal sealed class Recording { internal string category, name; internal Wav wav; }

        // File-only decoding with no Unity calls, so the library may run it on a worker thread.
        internal static List<Recording> Read(string modDirectory)
        {
            string root = Path.Combine(modDirectory, "Audio", "Cat");
            if (!Directory.Exists(root)) return null;
            return Directory.GetFiles(root, "*.wav", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => new Recording { category = Path.GetFileName(Path.GetDirectoryName(f)), name = Path.GetFileNameWithoutExtension(f), wav = Decode(f) }).ToList();
        }

        internal static CatVoiceBank Build(List<Recording> decoded)
        {
            if (decoded == null) return null;
            var bank = new CatVoiceBank();
            try
            {
                // The recordings were approved quiet, with levels relative to one another. Every one is raised
                // by the same gain, as far as the loudest allows, so that balance is kept.
                float peak = decoded.Count == 0 ? 1 : decoded.Max(d => d.wav.peak);
                bank.Gain = peak > 0 ? Mathf.Min(MaxGain, Headroom / peak) : 1;
                foreach (var d in decoded)
                {
                    var samples = d.wav.samples;
                    for (int i = 0; i < samples.Length; i++) samples[i] *= bank.Gain;
                    var clip = AudioClip.Create(d.name, samples.Length, 1, d.wav.rate, false);
                    clip.SetData(samples, 0);
                    bank.Add(d.category, clip);
                }
                return bank;
            }
            catch { bank.Dispose(); throw; }
        }

        internal static readonly string[] TouchPurrs = { "Cat_Purr_InhaleExhale_R06", "Cat_Purr_Snort_R11", "Cat_Purr_Snort_R12", "Cat_Rattle_SnortPurrExhale_R08", "Cat_PurrGreeting_N001", "Cat_Purr_N070" };
        internal static readonly string[] TouchMews = { "Cat_Mew_HelloBroken_R18", "Cat_Mew_HelloBroken_R19", "Cat_MewCry_N002", "Cat_MewCry_N006", "Cat_MewCry_N008", "Cat_Mew_Hello_N010", "Cat_MewCry_N013", "Cat_MewCry_N017", "Cat_MewCry_N018", "Cat_MewCry_N019", "Cat_MewCry_N020" };

        // -1 dBFS for the loudest peak; never more than +12 dB.
        internal const float Headroom = .89f, MaxGain = 4f;
        internal float Gain { get; private set; } = 1;

        void Add(string category, AudioClip clip)
        {
            all.Add(clip);
            void To(CatSound sound) { if (!pools.TryGetValue(sound, out var list)) pools[sound] = list = new List<AudioClip>(); list.Add(clip); }
            switch (category)
            {
                case "Calls":
                    calls.Add(clip);
                    To(clip.name.StartsWith("Cat_UrgentCry") ? CatSound.Urgent : clip.name.StartsWith("Cat_MewCry") ? CatSound.Cry : clip.name.StartsWith("Cat_Mew_Hello") ? CatSound.Hello : CatSound.Answer);
                    break;
                case "Purring":
                    if (clip.name.EndsWith("_Loop"))
                    {
                        // James preferred N027. Other approved loops vary between bouts only.
                        if (clip.name == "Cat_Purr_N027_Loop") purrLoops.Insert(0, clip);
                        else purrLoops.Add(clip);
                    }
                    else To(clip.name.Contains("Quiet_Close") ? CatSound.QuietPurr : CatSound.PurrAccent);
                    break;
                case "Breaths": To(CatSound.PurrAccent); break;
                case "Growling": To(CatSound.Growl); break;
                case "Eating": To(CatSound.Eat); break;
                case "Licking": To(CatSound.Lick); break;
                // James couldn't say which this one is, so it serves as either.
                case "Mouth": To(CatSound.Eat); To(CatSound.Lick); break;
            }
            // Touched: short and pleasant only. No cries, no long purrs, nothing over about 1.8 s.
            if (Array.IndexOf(TouchPurrs, clip.name) >= 0) To(CatSound.TouchPurr);
            if (Array.IndexOf(TouchMews, clip.name) >= 0) To(CatSound.TouchMew);
        }

        // Mono 16-bit PCM RIFF, the only format the approved set uses.
        internal sealed class Wav { internal float[] samples; internal int rate; internal float peak; }
        internal static float FilePeak(string path) => Decode(path).peak;

        static Wav Decode(string path)
        {
            var data = File.ReadAllBytes(path);
            if (data.Length < 12 || Tag(data, 0) != "RIFF" || Tag(data, 8) != "WAVE") throw new InvalidDataException("Not a WAV: " + path);
            int rate = 0, sampleStart = -1, sampleBytes = 0;
            for (int at = 12; at + 8 <= data.Length;)
            {
                string tag = Tag(data, at); int size = BitConverter.ToInt32(data, at + 4), body = at + 8;
                if (tag == "fmt ")
                {
                    if (BitConverter.ToInt16(data, body) != 1 || BitConverter.ToInt16(data, body + 2) != 1 || BitConverter.ToInt16(data, body + 14) != 16) throw new InvalidDataException("Expected mono PCM16: " + path);
                    rate = BitConverter.ToInt32(data, body + 4);
                }
                else if (tag == "data") { sampleStart = body; sampleBytes = Math.Min(size, data.Length - body); }
                at = body + size + (size & 1);
            }
            if (rate <= 0 || sampleStart < 0) throw new InvalidDataException("Incomplete WAV: " + path);
            var samples = new float[sampleBytes / 2]; float peak = 0;
            for (int i = 0; i < samples.Length; i++) { samples[i] = BitConverter.ToInt16(data, sampleStart + i * 2) / 32768f; peak = Math.Max(peak, Math.Abs(samples[i])); }
            return new Wav { samples = samples, rate = rate, peak = peak };
        }
        static string Tag(byte[] data, int at) => System.Text.Encoding.ASCII.GetString(data, at, 4);

        public void Dispose()
        {
            foreach (var clip in all) if (clip) { if (Application.isPlaying) Object.Destroy(clip); else Object.DestroyImmediate(clip); }
            all.Clear(); pools.Clear(); calls.Clear(); purrLoops.Clear();
        }
    }

    // One voice at a time, plus a purr loop underneath that gives way when the cat calls.
    internal sealed class CatVoice : IDisposable
    {
        // Set by the runtime from the game's own mixer, so the cat follows its volume settings.
        internal static AudioMixerGroup OutdoorGroup, CabGroup;
        const float PurrLevel = .7f, PurrFadeSeconds = .25f;
        readonly CatVoiceBank bank;
        readonly GameObject holder;
        readonly AudioSource voice, purr;
        readonly Dictionary<CatSound, int> lastPicked = new Dictionary<CatSound, int>();
        float clock, busyUntil, purrLevel;
        int lastPurr = -1;
        internal bool Purring => purrLevel > 0;
        // Still sounding, or in the short pause after a sound; nothing new starts until it's over.
        internal bool Sounding => clock < busyUntil;
        internal CatVoiceBank Bank => bank;
        internal int CycleIndex;

        internal CatVoice(Transform owner, CatVoiceBank bank)
        {
            this.bank = bank;
            holder = new GameObject("Owned cat voice");
            holder.transform.SetParent(owner, false);
            holder.transform.localPosition = new Vector3(0, .25f, .15f);
            AudioSource Source(float near, float far)
            {
                var s = holder.AddComponent<AudioSource>();
                s.playOnAwake = false; s.spatialBlend = 1; s.dopplerLevel = 0; s.rolloffMode = AudioRolloffMode.Logarithmic; s.minDistance = near; s.maxDistance = far;
                return s;
            }
            voice = Source(VoiceNear, VoiceFar); purr = Source(PurrNear, PurrFar);
            purr.clip = bank.PurrLoop; purr.loop = true; purr.volume = 0;
            ApplyReach();
        }

        // Full level within these distances, then falling off. 0.9.1 used 0.8 m and 0.4 m, which put a
        // cat 3 m away 11 dB down; these make it 8 dB louder at any distance beyond them.
        internal const float VoiceNear = 2f, VoiceFar = 24f, PurrNear = 1f, PurrFar = 5f, MaxSetting = 3f;
        static float Setting => Mathf.Clamp(Main.Settings.CatVoiceVolume, 0, MaxSetting);
        // Up to 100% the setting is the level; past it, the source can't get louder without clipping,
        // so the cat carries further instead (300% is about 9.5 dB more at a distance).
        static float Volume => Mathf.Min(1, Setting);
        internal static float Reach => Mathf.Max(1, Setting);
        internal float VoiceNearNow => voice.minDistance;

        void ApplyReach()
        {
            float reach = Reach;
            if (Mathf.Approximately(voice.minDistance, VoiceNear * reach)) return;
            voice.minDistance = VoiceNear * reach; voice.maxDistance = VoiceFar * reach;
            purr.minDistance = PurrNear * reach; purr.maxDistance = PurrFar * reach;
        }
        internal static bool OpensMouth(CatSound sound) => sound <= CatSound.Urgent;

        internal AudioClip Play(CatSound sound, bool inside)
        {
            if (clock < busyUntil) return null;
            var pool = bank.Pool(sound);
            if (pool.Count == 0) return null;
            // A pool of several never repeats itself back to back.
            lastPicked.TryGetValue(sound, out int previous);
            int pick = pool.Count == 1 ? 0 : (previous + UnityEngine.Random.Range(1, pool.Count)) % pool.Count;
            lastPicked[sound] = pick;
            PlayClip(pool[pick], inside);
            return pool[pick];
        }

        internal void PlayClip(AudioClip clip, bool inside)
        {
            voice.Stop(); ApplyReach();
            voice.clip = clip; voice.volume = Volume;
            voice.outputAudioMixerGroup = inside ? CabGroup : OutdoorGroup;
            voice.Play();
            busyUntil = clock + clip.length + .4f;
        }

        internal void StopSound(CatSound sound)
        {
            // End an action-owned sound with that action; never cut an unrelated call.
            if (!bank.Pool(sound).Contains(voice.clip)) return;
            voice.Stop(); voice.clip = null; busyUntil = clock;
        }

        internal void Tick(float dt, bool contented, bool inside)
        {
            clock += dt; ApplyReach();
            bool newBout = purrLevel <= 0;
            float wanted = contented && clock >= busyUntil ? PurrLevel : 0;
            purrLevel = Mathf.MoveTowards(purrLevel, wanted, dt / PurrFadeSeconds);
            // The route follows the cat in and out of the cab, so a purr started outside gets the cab's muffling.
            var group = inside ? CabGroup : OutdoorGroup;
            if (purr.outputAudioMixerGroup != group) purr.outputAudioMixerGroup = group;
            if (purrLevel > 0 && !purr.isPlaying)
            {
                int count = bank.PurrLoops.Count;
                if (newBout && count > 0)
                {
                    lastPurr = count == 1 || lastPurr < 0 ? 0 : (lastPurr + UnityEngine.Random.Range(1, count)) % count;
                    purr.clip = bank.PurrLoops[lastPurr];
                }
                purr.Play();
            }
            else if (purrLevel <= 0 && purr.isPlaying) purr.Stop();
            purr.volume = purrLevel * Volume;
        }

        // While the cat isn't updating (paused, awaiting restore, lost its frame) nothing would fade the
        // loop, so it stops outright. It fades back in once the cat is content again.
        internal void Silence()
        {
            purrLevel = 0; purr.volume = 0;
            if (purr.isPlaying) purr.Stop();
        }

        internal AudioMixerGroup PurrRoute => purr.outputAudioMixerGroup;
        internal float PurrVolume => purr.volume;
        internal AudioClip PurrClip => purr.clip;

        public void Dispose()
        {
            if (!holder) return;
            if (Application.isPlaying) Object.Destroy(holder); else Object.DestroyImmediate(holder);
        }
    }
}
