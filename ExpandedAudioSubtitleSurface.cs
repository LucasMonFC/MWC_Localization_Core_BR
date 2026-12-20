using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using HutongGames.PlayMaker;
using UnityEngine;
using AudioPlay = HutongGames.PlayMaker.Actions.AudioPlay;

namespace MWC_Localization_Core
{
    /// <summary>
    /// Plays Portuguese transcript segments in sync with selected game audio clips.
    /// Monitors broadcast channels and AudioSources with a clip or GameObject
    /// named in expanded_subtitles.txt.
    /// </summary>
    public sealed class ExpandedAudioSubtitleSurface : ITranslationSurface
    {
        private const string SubtitlePath = "GUI/Indicators/Subtitles";
        private const string SubtitleShadowName = "Shadow";
        private const string TelevisionProgramsPath = "Systems/TV/TVPrograms";
        private const string TelevisionSourceName = "AudioSourceTV";
        private const float TelevisionIdleInterval = 0.25f;
        private const float AudioRewindTolerance = 0.25f;
        private const float MaxSubtitleDistance = 7f;
        private const float MinimumAudibleSourceVolume = 0.01f;
        private const float OverheadCharacterSize = 0.0125f;
        private const int OverheadFontSize = 48;
        private const int OverheadSingleLineMaxChars = 45;

        private sealed class SubtitleSegment
        {
            public float Timestamp;
            public float Duration;
            public string Text;
        }

        private sealed class OverheadTrack
        {
            public AudioSource Source;
            public AudioClip Clip;
            public List<SubtitleSegment> Segments;
            public int NextSegmentIndex;
            public float LastAudioTime = -1f;
            public float CurrentSegmentEnd;
            public string CurrentCaption;
            public string FormattedCaption;
            public GameObject Root;
            public TextMesh Mesh;
            public TextMesh ShadowMesh;
            public MeshRenderer Renderer;
            public MeshRenderer ShadowRenderer;
        }

        private readonly Dictionary<string, List<SubtitleSegment>> clipSubtitles =
            new Dictionary<string, List<SubtitleSegment>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<SubtitleSegment>> objectSubtitles =
            new Dictionary<string, List<SubtitleSegment>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> overheadClipTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> overheadObjectTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Only MasterAudio owns the state of a variation. Unknown or externally
        // played sources stay on the direct path, even when their group is idle.
        private sealed class Voice
        {
            public AudioSource Source;
            public SoundGroupVariation Variation;
            public int Priority;
            public bool ChangesClip;
            public AudioClip ClassifiedClip;
            public float RefreshClassification;
            public bool Overhead;
        }

        private sealed class VoiceGroup
        {
            public MasterAudioGroup Group;
            public readonly List<Voice> Voices = new List<Voice>();
            public int NextProbe;
            private int window;
            private int remainder;

            // Match the old round-robin deadline for each group. Spread the
            // remainder across its window instead of rounding up every frame.
            public int ProbeCount(float fraction)
            {
                int count = Voices.Count;
                int limit = Math.Max(1, (int)Math.Ceiling(count * fraction));
                if (limit <= 1 || limit >= count)
                {
                    window = remainder = 0;
                    return Math.Min(limit, count);
                }

                int frames = (count + limit - 1) / limit;
                if (frames != window)
                {
                    window = frames;
                    remainder = window - 1;
                }
                remainder += count;
                int probes = remainder / window;
                remainder -= probes * window;
                return probes;
            }
        }

        private readonly List<VoiceGroup> groups = new List<VoiceGroup>();
        private readonly List<Voice> directSources = new List<Voice>();
        private readonly List<Voice> playing = new List<Voice>();
        private AudioListener[] listeners;
        private readonly List<Vector3> listenerPositions = new List<Vector3>(3);
        private readonly List<OverheadTrack> overheadTracks = new List<OverheadTrack>();
        private readonly Func<bool> isEnabled;
        private int listenerFrame = -1;
        private float nextListenerSearch;

        private string assetsFolder;
        private TextMesh subtitleMesh;
        private TextMesh shadowMesh;
        private AudioSource televisionSource;
        private FsmGameObject currentTelevision;
        private TelevisionPlayback televisionSchedule;
        private TelevisionPlayback televisionAds;
        private float nextTelevisionProbe;
        private AudioClip lastTelevisionClip;
        private List<SubtitleSegment> televisionSegments;
        private float televisionClipLength;
        private float televisionWindowStart;
        private float televisionWindowEnd;
        private string televisionCaption;
        private AudioSource currentSource;
        private AudioClip currentClip;
        private bool currentIsBroadcast;
        private List<SubtitleSegment> currentSegments;
        private int nextSegmentIndex;
        private float lastAudioTime = -1f;
        private float currentSegmentEnd;
        private string currentCaption;
        private bool subtitleDataLoaded;
        private bool warnedMissingFile;
        private bool warnedMissingHud;

        public ExpandedAudioSubtitleSurface(Func<bool> isEnabled)
        {
            this.isEnabled = isEnabled;
        }

        public string Name { get { return "ExpandedAudioSubtitleSurface"; } }
        public SurfaceCadence Cadence { get { return SurfaceCadence.PerFrame; } }
        public bool IsComplete { get { return groups.Count == 0 && directSources.Count == 0 && televisionSource == null; } }

        public void Initialize(TranslationContext ctx)
        {
            assetsFolder = ctx != null ? ctx.AssetsFolder : null;
            warnedMissingFile = false;
            warnedMissingHud = false;
        }

        public int InitialPass()
        {
            if (!IsEnabled())
            {
                if (subtitleDataLoaded)
                {
                    Reset();
                    ClearTranslations();
                }
                return 0;
            }

            if (Application.loadedLevelName != "GAME") return 0;
            LoadSubtitleData();
            if (clipSubtitles.Count == 0 && objectSubtitles.Count == 0)
                return 0;

            BindSubtitleMeshes();
            listeners = Resources.FindObjectsOfTypeAll<AudioListener>();
            listenerFrame = -1;
            nextListenerSearch = Time.unscaledTime + 0.1f;
            ScanAudioSources();
            return 0;
        }

        public int MonitorTick(float deltaTime)
        {
            // A HUD track is already classified. TV one-shots have a separate clock.
            if (currentSegments != null && (currentSource == null || (currentSource != televisionSource
                && (!IsSourcePlayingAudibly(currentSource) || currentSource.clip != currentClip || !IsSourceInRange(currentSource)))))
                StopCurrentTrack();

            UpdateTelevisionTrack();
            UpdateTracks();

            if (currentSource == null || currentSegments == null || currentSegments.Count == 0)
                return 0;

            // TV one-shots have their own clock. Never advance them with the
            // AudioSource's main channel (which can stay at zero throughout).
            if (currentSource == televisionSource)
            {
                WriteHudText(currentCaption);
                return 0;
            }

            float audioTime = currentSource.time;
            if (lastAudioTime >= 0f && audioTime < lastAudioTime - AudioRewindTolerance)
            {
                nextSegmentIndex = 0;
                HideCurrentCaption();
            }
            lastAudioTime = audioTime;

            if (currentCaption != null && audioTime >= currentSegmentEnd)
                HideCurrentCaption();

            // If playback advanced across more than one timestamp between ticks,
            // show only the newest segment that is currently due.
            while (nextSegmentIndex < currentSegments.Count
                && audioTime >= currentSegments[nextSegmentIndex].Timestamp)
            {
                SubtitleSegment segment = currentSegments[nextSegmentIndex++];
                currentCaption = segment.Text;
                currentSegmentEnd = GetSegmentEnd(segment, nextSegmentIndex, currentSegments, currentSource);
            }

            if (currentCaption != null && audioTime < currentSegmentEnd)
                WriteHudText(currentCaption);

            return 0;
        }

        public void Reset()
        {
            StopCurrentTrack();
            ClearSourceIndex();
            listeners = null;
            listenerPositions.Clear();
            listenerFrame = -1;
            nextListenerSearch = 0f;
            ClearOverheadTracks();
            subtitleMesh = null;
            shadowMesh = null;
        }

        public void ClearTranslations()
        {
            clipSubtitles.Clear();
            objectSubtitles.Clear();
            overheadClipTargets.Clear();
            overheadObjectTargets.Clear();
            subtitleDataLoaded = false;
        }

        private int LoadSubtitleFile()
        {
            if (string.IsNullOrEmpty(assetsFolder))
                return 0;

            string path = Path.Combine(assetsFolder, "expanded_subtitles.txt");
            if (!File.Exists(path))
            {
                if (!warnedMissingFile)
                {
                    warnedMissingFile = true;
                    CoreConsole.Warning("[ExpandedAudioSubtitleSurface] Arquivo não encontrado: " + path);
                }
                return 0;
            }

            int loaded = 0;
            string[] lines = File.ReadAllLines(path, Encoding.UTF8);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line) || line.Trim().Length == 0)
                    continue;

                if (line.TrimStart().StartsWith("#", StringComparison.Ordinal))
                    continue;

                if (line.StartsWith("OVERHEAD|", StringComparison.Ordinal))
                {
                    string[] overheadFields = line.Split(new char[] { '|' }, 3);
                    if (overheadFields.Length == 3 && overheadFields[2].Trim().Length > 0)
                    {
                        if (overheadFields[1] == "CLIP")
                            overheadClipTargets.Add(overheadFields[2].Trim());
                        else if (overheadFields[1] == "OBJECT")
                            overheadObjectTargets.Add(overheadFields[2].Trim());
                        else
                            CoreConsole.Warning("[ExpandedAudioSubtitleSurface] Tipo overhead inválido na linha " + (i + 1));
                    }
                    else
                    {
                        CoreConsole.Warning("[ExpandedAudioSubtitleSurface] Metadado overhead inválido na linha " + (i + 1));
                    }
                    continue;
                }

                string[] fields = line.Split(new char[] { '|' }, 5);
                if (fields.Length != 5)
                {
                    CoreConsole.Warning("[ExpandedAudioSubtitleSurface] Linha " + (i + 1) + " inválida em expanded_subtitles.txt");
                    continue;
                }

                string targetType = fields[0].Trim();
                string targetName = fields[1].Trim();
                float timestamp;
                float duration;
                if ((targetType != "CLIP" && targetType != "OBJECT")
                    || targetName.Length == 0
                    || !float.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out timestamp)
                    || !float.TryParse(fields[3], NumberStyles.Float, CultureInfo.InvariantCulture, out duration)
                    || timestamp < 0f || duration < 0f || fields[4].Length == 0)
                {
                    CoreConsole.Warning("[ExpandedAudioSubtitleSurface] Linha " + (i + 1) + " inválida em expanded_subtitles.txt");
                    continue;
                }

                Dictionary<string, List<SubtitleSegment>> destination = targetType == "CLIP" ? clipSubtitles : objectSubtitles;
                List<SubtitleSegment> script;
                if (!destination.TryGetValue(targetName, out script))
                {
                    script = new List<SubtitleSegment>();
                    destination[targetName] = script;
                }

                script.Add(new SubtitleSegment
                {
                    Timestamp = timestamp,
                    Duration = duration,
                    Text = fields[4]
                });
                loaded++;
            }

            SortScripts(clipSubtitles);
            SortScripts(objectSubtitles);
            return loaded;
        }

        private bool IsEnabled()
        {
            return isEnabled == null || isEnabled();
        }

        private void LoadSubtitleData()
        {
            if (subtitleDataLoaded)
                return;

            int segmentCount = LoadSubtitleFile();
            subtitleDataLoaded = true;
            int scriptCount = clipSubtitles.Count + objectSubtitles.Count;
            if (segmentCount > 0)
                CoreConsole.Print("[ExpandedAudioSubtitleSurface] Carregou " + scriptCount + " roteiros de áudio e " + segmentCount + " trechos");
        }

        private static void SortScripts(Dictionary<string, List<SubtitleSegment>> scripts)
        {
            foreach (List<SubtitleSegment> segments in scripts.Values)
                segments.Sort(delegate(SubtitleSegment left, SubtitleSegment right) { return left.Timestamp.CompareTo(right.Timestamp); });
        }

        private void BindSubtitleMeshes()
        {
            if (subtitleMesh != null)
                return;

            GameObject subtitleObject = LocalizationUtils.FindGameObjectIncludingInactive(SubtitlePath);
            if (subtitleObject != null)
            {
                subtitleMesh = subtitleObject.GetComponent<TextMesh>();
                Transform shadow = subtitleObject.transform.Find(SubtitleShadowName);
                if (shadow != null)
                    shadowMesh = shadow.GetComponent<TextMesh>();
            }

            if (subtitleMesh == null && !warnedMissingHud)
            {
                warnedMissingHud = true;
                CoreConsole.Warning("[ExpandedAudioSubtitleSurface] HUD de legendas não encontrado em " + SubtitlePath);
            }
        }

        private void ClearSourceIndex()
        {
            groups.Clear();
            directSources.Clear();
            playing.Clear();
            televisionSource = null;
            currentTelevision = null;
            televisionSchedule = null;
            televisionAds = null;
            nextTelevisionProbe = 0f;
            lastTelevisionClip = null;
            televisionSegments = null;
            televisionCaption = null;
            televisionClipLength = televisionWindowStart = televisionWindowEnd = 0f;
        }

        private void ScanAudioSources()
        {
            ClearSourceIndex();
            var byGroup = new Dictionary<MasterAudioGroup, VoiceGroup>();
            AudioSource[] sources = Resources.FindObjectsOfTypeAll<AudioSource>();
            int count = 0;
            for (int i = 0; i < sources.Length; i++)
            {
                AudioSource source = sources[i];
                if (source == null) continue;
                if (clipSubtitles.Count != 0 && source.gameObject.name == TelevisionSourceName)
                {
                    televisionSource = source;
                    count++;
                    continue;
                }
                bool changesClip = clipSubtitles.Count != 0 && IsBroadcastSource(source);
                if (!changesClip && !TryResolveScript(source, out _)) continue;

                var voice = new Voice { Source = source, Priority = count++, ChangesClip = changesClip };
                if (changesClip)
                {
                    directSources.Add(voice);
                    continue;
                }

                var variation = source.GetComponent<SoundGroupVariation>();
                var owner = variation != null && variation.VarAudio == source && !source.playOnAwake
                    ? variation.ParentGroup : null;
                if (owner == null || (source.isPlaying && !variation.IsPlaying))
                {
                    directSources.Add(voice);
                    continue;
                }

                if (!byGroup.TryGetValue(owner, out var group))
                {
                    group = new VoiceGroup { Group = owner };
                    groups.Add(group);
                    byGroup.Add(owner, group);
                }
                voice.Variation = variation;
                group.Voices.Add(voice);
            }

            if (televisionSource != null)
            {
                GameObject programs = LocalizationUtils.FindGameObjectIncludingInactive(TelevisionProgramsPath);
                if (programs != null)
                {
                    foreach (PlayMakerFSM fsm in programs.GetComponents<PlayMakerFSM>())
                    {
                        switch (fsm.FsmName)
                        {
                            case "Functions": currentTelevision = fsm.FsmVariables?.FindFsmGameObject("CurrentTV"); break;
                            case "Schedule": televisionSchedule = new TelevisionPlayback(fsm); break;
                            case "ADs": televisionAds = new TelevisionPlayback(fsm); break;
                        }
                    }
                }
                if (televisionSchedule == null || televisionAds == null)
                    CoreConsole.Print("[ExpandedAudioSubtitleSurface] TV: programação ou anúncios do PlayMaker não encontrados");
            }

            CoreConsole.Print("[ExpandedAudioSubtitleSurface] Fontes de áudio monitoradas: " + count);
        }

        // The radio FSMs assign clips after the initial scan and move the
        // channels to the active radio, so match the scene's source names.
        private static bool IsBroadcastSource(AudioSource source)
        {
            string name = source.gameObject.name;
            return name == "Channel1" || name == "Folk";
        }

        // External scripts can call AudioSource.Play without notifying MasterAudio.
        // Spread a compatibility sweep over ~100 ms, then promote any bypassed
        // source to per-frame polling. Normal MasterAudio playback never waits.
        private void CollectPlayingSources()
        {
            playing.Clear();
            for (int i = directSources.Count - 1; i >= 0; i--)
            {
                Voice voice = directSources[i];
                if (voice.Source == null) directSources.RemoveAt(i);
                else if (IsSourcePlayingAudibly(voice.Source)) AddPlaying(voice);
            }

            float fraction = Math.Min(1f, Time.unscaledDeltaTime * 10f);
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                VoiceGroup group = groups[i];
                var voices = group.Voices;
                bool missing = group.Group == null;
                bool active = !missing && group.Group.ActiveVoices > 0;
                int probes = missing ? voices.Count : group.ProbeCount(fraction);
                for (int j = 0; j < probes && voices.Count > 0; j++)
                {
                    if (group.NextProbe >= voices.Count) group.NextProbe = 0;
                    Voice voice = voices[group.NextProbe];
                    if (voice.Source == null)
                    {
                        voices.RemoveAt(group.NextProbe);
                        continue;
                    }
                    if (missing || voice.Variation == null
                        || ((!active || !voice.Variation.IsPlaying) && voice.Source.isPlaying))
                    {
                        voices.RemoveAt(group.NextProbe);
                        directSources.Add(voice);
                        if (IsSourcePlayingAudibly(voice.Source)) AddPlaying(voice);
                        continue;
                    }
                    group.NextProbe++;
                }

                if (voices.Count == 0)
                {
                    groups.RemoveAt(i);
                    continue;
                }
                if (!active) continue;
                for (int j = 0; j < voices.Count; j++)
                {
                    Voice voice = voices[j];
                    if (voice.Variation.IsPlaying && IsSourcePlayingAudibly(voice.Source))
                        AddPlaying(voice);
                }
            }
        }

        // Only audible candidates need ordering. Preserve Resources order even
        // when several groups start or swap voices during the same frame.
        private void AddPlaying(Voice voice)
        {
            int at = playing.Count;
            while (at > 0 && playing[at - 1].Priority > voice.Priority) at--;
            playing.Insert(at, voice);
        }

        // Keep inactive photo/death cameras too. Switching to a known listener
        // should work immediately, even between two searches for new listeners.
        private void UpdateListenerPositions()
        {
            if (listenerFrame == Time.frameCount) return;
            listenerFrame = Time.frameCount;
            listenerPositions.Clear();
            CollectListenerPositions();
            if (listenerPositions.Count > 0 || Time.unscaledTime < nextListenerSearch) return;

            nextListenerSearch = Time.unscaledTime + 0.1f;
            listeners = Resources.FindObjectsOfTypeAll<AudioListener>();
            CollectListenerPositions();
        }

        private void CollectListenerPositions()
        {
            if (listeners == null) return;
            foreach (var listener in listeners)
                if (listener != null && listener.isActiveAndEnabled && listener.gameObject.activeInHierarchy)
                    listenerPositions.Add(listener.transform.position);
        }

        private static bool IsSourcePlayingAudibly(AudioSource source)
        {
            return source != null && source.isPlaying && IsSourceUnmuted(source);
        }

        private static bool IsSourceUnmuted(AudioSource source)
        {
            return source.isActiveAndEnabled && !source.mute
                && source.volume >= MinimumAudibleSourceVolume && !AudioListener.pause
                && AudioListener.volume >= MinimumAudibleSourceVolume;
        }

        private bool IsSourceInRange(AudioSource source)
        {
            if (source.spatialBlend <= 0.01f) return true;

            // Some 3D clips carry far beyond conversation distance.
            float range = source.maxDistance;
            if (range <= 0f || range > MaxSubtitleDistance)
                range = MaxSubtitleDistance;
            return NearestListenerDistanceSquared(source.transform.position) <= range * range;
        }

        private float NearestListenerDistanceSquared(Vector3 position)
        {
            UpdateListenerPositions();
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < listenerPositions.Count; i++)
            {
                float distance = (position - listenerPositions[i]).sqrMagnitude;
                if (distance < nearest) nearest = distance;
            }
            return nearest;
        }

        private bool IsOverheadSource(Voice voice, AudioClip clip)
        {
            // A distant source can remain audible for many frames. Refresh a
            // stable clip occasionally in case another mod renamed its owner.
            if (clip != voice.ClassifiedClip || Time.unscaledTime >= voice.RefreshClassification)
            {
                voice.ClassifiedClip = clip;
                voice.RefreshClassification = Time.unscaledTime + 0.5f;
                voice.Overhead = (clip != null && overheadClipTargets.Count != 0 && overheadClipTargets.Contains(clip.name))
                    || (overheadObjectTargets.Count != 0 && overheadObjectTargets.Contains(voice.Source.gameObject.name));
            }
            return voice.Overhead;
        }

        private bool TryResolveScript(AudioSource source, out List<SubtitleSegment> script)
        {
            script = null;
            if (source == null)
                return false;

            if (objectSubtitles.Count != 0)
            {
                GameObject owner = source.gameObject;
                if (owner != null && objectSubtitles.TryGetValue(owner.name, out script))
                    return true;
            }

            if (clipSubtitles.Count == 0) return false;
            AudioClip clip = source.clip;
            return clip != null && clipSubtitles.TryGetValue(clip.name, out script);
        }

        private static float GetSegmentEnd(
            SubtitleSegment segment,
            int nextIndex,
            List<SubtitleSegment> segments,
            AudioSource source)
        {
            if (segment.Duration > 0f)
                return segment.Timestamp + segment.Duration;

            if (nextIndex < segments.Count)
                return Math.Max(segment.Timestamp, segments[nextIndex].Timestamp);

            if (source != null && source.clip != null)
                return Math.Max(segment.Timestamp, source.clip.length);

            return segment.Timestamp + 3f;
        }

        private void WriteHudText(string text)
        {
            if (subtitleMesh == null)
                BindSubtitleMeshes();
            if (subtitleMesh != null && subtitleMesh.text != text)
                subtitleMesh.text = text;
            if (shadowMesh != null && shadowMesh.text != text)
                shadowMesh.text = text;
        }

        private void HideCurrentCaption()
        {
            string captionToClear = currentCaption;
            if (captionToClear != null && subtitleMesh != null && subtitleMesh.text == captionToClear)
                subtitleMesh.text = string.Empty;
            if (captionToClear != null && shadowMesh != null && shadowMesh.text == captionToClear)
                shadowMesh.text = string.Empty;
            currentCaption = null;
            currentSegmentEnd = 0f;
        }

        private void StopCurrentTrack()
        {
            HideCurrentCaption();
            currentSource = null;
            currentClip = null;
            currentIsBroadcast = false;
            currentSegments = null;
            nextSegmentIndex = 0;
            lastAudioTime = -1f;
        }

        // Schedule and ADs each have one AudioPlay per playback state. Cache the
        // action, including a miss, but read its live clip variable and clock.
        private sealed class TelevisionPlayback
        {
            private readonly PlayMakerFSM fsm;
            private FsmState state;
            private AudioPlay play;

            public TelevisionPlayback(PlayMakerFSM fsm)
            {
                this.fsm = fsm;
            }

            public AudioClip GetOneShot(out float time)
            {
                time = 0f;
                if (fsm == null || !fsm.isActiveAndEnabled) return null;
                FsmState active = fsm.Fsm?.ActiveState;
                if (active == null) return null;
                if (active != state)
                {
                    state = active;
                    play = null;
                    foreach (var action in state.Actions)
                    {
                        if (action is AudioPlay audioPlay)
                        {
                            play = audioPlay;
                            break;
                        }
                    }
                }
                if (play == null || !play.Enabled) return null;
                // PlayOneShot starts on state entry, even if the TV is off.
                time = state.StateTime;
                return play.oneShotClip?.Value as AudioClip;
            }
        }

        private void UpdateTelevisionTrack()
        {
            if (nextTelevisionProbe > 0f && Time.unscaledTime < nextTelevisionProbe) return;
            AudioSource source = televisionSource;
            if (source == null) return;

            if (!IsSourceUnmuted(source))
            {
                nextTelevisionProbe = Time.unscaledTime + TelevisionIdleInterval;
                if (currentSource == source) StopCurrentTrack();
                return;
            }
            nextTelevisionProbe = 0f;
            GameObject television = currentTelevision?.Value;
            if (television != null)
            {
                float distance = television.activeInHierarchy
                    ? NearestListenerDistanceSquared(television.transform.position)
                    : float.PositiveInfinity;
                if (distance > MaxSubtitleDistance * MaxSubtitleDistance)
                {
                    // Keep frame precision near the 7 m boundary and on camera changes.
                    const float far = MaxSubtitleDistance + 2f;
                    if (distance > far * far && distance < float.PositiveInfinity)
                        nextTelevisionProbe = Time.unscaledTime + 0.1f;
                    if (currentSource == source) StopCurrentTrack();
                    return;
                }
            }
            else if (!IsSourceInRange(source))
            {
                if (currentSource == source) StopCurrentTrack();
                return;
            }

            float time = 0f;
            AudioClip clip = televisionAds?.GetOneShot(out time);
            if (clip == null) clip = televisionSchedule?.GetOneShot(out time);
            bool oneShot = clip != null;
            if (!oneShot && source.isPlaying)
            {
                clip = source.clip;
                time = source.time;
            }
            if (clip != lastTelevisionClip)
            {
                lastTelevisionClip = clip;
                televisionSegments = null;
                televisionWindowEnd = 0f;
                televisionCaption = null;
                if (clip != null)
                {
                    televisionClipLength = clip.length;
                    string name = clip.name;
                    clipSubtitles.TryGetValue(name, out televisionSegments);
                    if (CoreConsole.DebugEnabled)
                        CoreConsole.Print($"[ExpandedAudioSubtitleSurface] TV: {name}, {(oneShot ? "PlayOneShot" : "Play")}, {time:F1}s, {televisionSegments?.Count ?? 0} trechos");
                }
            }
            if (clip == null || televisionSegments == null || time >= televisionClipLength)
            {
                if (currentSource == source) StopCurrentTrack();
                return;
            }

            if (time < televisionWindowStart || time >= televisionWindowEnd)
                ResolveTelevisionCaption(time);
            else if (currentSource == source)
                return;
            if (televisionCaption == null)
            {
                if (currentSource == source) StopCurrentTrack();
                return;
            }

            // Let audible TV cues take priority over a broadcast already on the HUD.
            // Leave nearby character dialogue on the HUD until its track ends.
            if (currentSource != null && currentSource != source && !currentIsBroadcast)
                return;

            if (currentSource != source || currentClip != clip)
            {
                StopCurrentTrack();
                currentSource = source;
                currentClip = clip;
                currentSegments = televisionSegments;
            }
            currentCaption = televisionCaption;
        }

        // Cache silent gaps too. Seeking or restarting the same clip can cross
        // either boundary, so locate the cue by its actual playback time.
        private void ResolveTelevisionCaption(float time)
        {
            var segments = televisionSegments;
            int low = 0;
            int high = segments.Count;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (segments[mid].Timestamp <= time) low = mid + 1;
                else high = mid;
            }

            televisionWindowEnd = low < segments.Count ? segments[low].Timestamp : televisionClipLength;
            if (low == 0)
            {
                televisionWindowStart = 0f;
                televisionCaption = null;
                return;
            }

            SubtitleSegment segment = segments[low - 1];
            televisionWindowStart = segment.Timestamp;
            televisionCaption = segment.Text;
            if (segment.Duration <= 0f) return;

            float end = segment.Timestamp + segment.Duration;
            if (time >= end)
            {
                televisionWindowStart = end;
                televisionCaption = null;
            }
            else if (end < televisionWindowEnd)
                televisionWindowEnd = end;
        }

        private void UpdateTracks()
        {
            bool hasOverhead = overheadClipTargets.Count != 0 || overheadObjectTargets.Count != 0;
            if (!hasOverhead && currentSource != null) return;

            for (int i = overheadTracks.Count - 1; i >= 0; i--)
            {
                OverheadTrack track = overheadTracks[i];
                // Keep tracking distant overhead speech so it can appear mid-clip.
                if (!IsSourcePlayingAudibly(track.Source) || track.Source.clip != track.Clip)
                {
                    DestroyOverheadLabel(track);
                    overheadTracks.RemoveAt(i);
                }
            }

            CollectPlayingSources();
            for (int i = 0; i < playing.Count; i++)
            {
                Voice voice = playing[i];
                AudioSource source = voice.Source;
                if (source == currentSource || (hasOverhead && FindOverheadTrack(source) != null)) continue;
                AudioClip clip = source.clip;
                bool overhead = hasOverhead && IsOverheadSource(voice, clip);
                if (!overhead && (currentSource != null || !IsSourceInRange(source))) continue;

                if (!TryResolveScript(source, out var script) || script.Count == 0) continue;
                if (overhead)
                {
                    overheadTracks.Add(new OverheadTrack { Source = source, Clip = clip, Segments = script });
                    continue;
                }

                currentSource = source;
                currentClip = clip;
                currentIsBroadcast = voice.ChangesClip;
                currentSegments = script;
                nextSegmentIndex = 0;
                lastAudioTime = -1f;
                currentSegmentEnd = 0f;
                currentCaption = null;
                if (!hasOverhead) break;
            }

            Camera camera = null;
            bool lookedUpCamera = false;
            for (int i = 0; i < overheadTracks.Count; i++)
            {
                OverheadTrack track = overheadTracks[i];
                TickOverheadTrack(track);
                if (track.CurrentCaption == null || track.LastAudioTime >= track.CurrentSegmentEnd) continue;
                if (!lookedUpCamera)
                {
                    camera = Camera.main;
                    lookedUpCamera = true;
                }
                WriteOverheadText(track, camera);
            }
        }

        private OverheadTrack FindOverheadTrack(AudioSource source)
        {
            for (int i = 0; i < overheadTracks.Count; i++)
            {
                if (overheadTracks[i].Source == source)
                    return overheadTracks[i];
            }
            return null;
        }

        private void TickOverheadTrack(OverheadTrack track)
        {
            if (track == null || track.Source == null || track.Segments == null || track.Segments.Count == 0)
                return;

            float audioTime = track.Source.time;
            if (track.LastAudioTime >= 0f && audioTime < track.LastAudioTime - AudioRewindTolerance)
            {
                track.NextSegmentIndex = 0;
                HideOverheadCaption(track);
            }
            track.LastAudioTime = audioTime;

            if (track.CurrentCaption != null && audioTime >= track.CurrentSegmentEnd)
                HideOverheadCaption(track);

            while (track.NextSegmentIndex < track.Segments.Count
                && audioTime >= track.Segments[track.NextSegmentIndex].Timestamp)
            {
                SubtitleSegment segment = track.Segments[track.NextSegmentIndex++];
                if (track.CurrentCaption != segment.Text)
                    track.FormattedCaption = null;
                track.CurrentCaption = segment.Text;
                track.CurrentSegmentEnd = GetSegmentEnd(segment, track.NextSegmentIndex, track.Segments, track.Source);
            }
        }

        private void WriteOverheadText(OverheadTrack track, Camera camera)
        {
            Vector3 sourcePosition = track.Source.transform.position;
            float distance = camera == null ? float.PositiveInfinity : Vector3.Distance(camera.transform.position, sourcePosition);
            if (distance > MaxSubtitleDistance)
            {
                if (track.Renderer != null && track.Renderer.enabled) HideOverheadLabel(track);
                return;
            }

            EnsureOverheadLabel(track);
            if (track.Root == null || track.Mesh == null) return;

            if (track.FormattedCaption == null)
            {
                track.FormattedCaption = WrapOverheadText("\"" + track.CurrentCaption + "\"", OverheadSingleLineMaxChars);
                track.Mesh.text = track.FormattedCaption;
                if (track.ShadowMesh != null) track.ShadowMesh.text = track.FormattedCaption;
            }

            if (track.Renderer != null && !track.Renderer.enabled)
                track.Renderer.enabled = true;
            if (track.ShadowRenderer != null && !track.ShadowRenderer.enabled)
                track.ShadowRenderer.enabled = true;

            track.Root.transform.position = sourcePosition + Vector3.up * 0.6f;
            track.Root.transform.rotation = camera.transform.rotation;
            float scale = Mathf.Clamp(distance * 0.15f, 1f, 3f);
            track.Root.transform.localScale = new Vector3(scale, scale, scale);
        }

        private static string WrapOverheadText(string text, int maxLineLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLineLength)
                return text;

            for (int i = 1; i < text.Length - 1; i++)
            {
                if ((text[i] == '-' || text[i] == '–') && text[i - 1] == ' ' && text[i + 1] == ' ')
                {
                    return text.Substring(0, i).TrimEnd() + "\n" + text.Substring(i).TrimStart();
                }
            }

            int midpoint = text.Length / 2;
            int nearestSpace = -1;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == ' ' && (nearestSpace < 0
                    || Mathf.Abs(i - midpoint) < Mathf.Abs(nearestSpace - midpoint)))
                    nearestSpace = i;
            }
            if (nearestSpace < 0)
                return text;
            return text.Substring(0, nearestSpace) + "\n" + text.Substring(nearestSpace + 1);
        }

        private void EnsureOverheadLabel(OverheadTrack track)
        {
            if (track == null || track.Root != null)
                return;

            if (subtitleMesh == null || subtitleMesh.font == null)
                BindSubtitleMeshes();
            if (subtitleMesh == null || subtitleMesh.font == null)
                return;

            track.FormattedCaption = null;
            track.Root = new GameObject("MWC_Localization_OverheadSubtitle");
            UnityEngine.Object.DontDestroyOnLoad(track.Root);
            track.Mesh = track.Root.AddComponent<TextMesh>();
            ConfigureOverheadMesh(track.Mesh, false);
            track.Renderer = track.Root.GetComponent<MeshRenderer>();

            GameObject shadowObject = new GameObject("Shadow");
            shadowObject.transform.parent = track.Root.transform;
            shadowObject.transform.localPosition = new Vector3(1f / 160f, -1f / 160f, 0.0125f);
            track.ShadowMesh = shadowObject.AddComponent<TextMesh>();
            ConfigureOverheadMesh(track.ShadowMesh, true);
            track.ShadowRenderer = shadowObject.GetComponent<MeshRenderer>();
        }

        private void ConfigureOverheadMesh(TextMesh mesh, bool shadow)
        {
            if (mesh == null)
                return;

            mesh.anchor = TextAnchor.LowerCenter;
            mesh.alignment = TextAlignment.Center;
            mesh.fontSize = OverheadFontSize;
            mesh.characterSize = OverheadCharacterSize;
            mesh.richText = false;
            mesh.fontStyle = subtitleMesh != null ? subtitleMesh.fontStyle : FontStyle.Normal;
            mesh.color = shadow
                ? (shadowMesh != null ? shadowMesh.color : Color.black)
                : (subtitleMesh != null ? subtitleMesh.color : Color.white);
            if (subtitleMesh != null && subtitleMesh.font != null)
                mesh.font = subtitleMesh.font;

            MeshRenderer renderer = mesh.GetComponent<MeshRenderer>();
            if (renderer != null && subtitleMesh != null)
            {
                MeshRenderer sourceRenderer = subtitleMesh.GetComponent<MeshRenderer>();
                if (sourceRenderer != null && sourceRenderer.sharedMaterial != null)
                    renderer.sharedMaterial = sourceRenderer.sharedMaterial;
            }
        }

        private void HideOverheadCaption(OverheadTrack track)
        {
            if (track == null)
                return;
            track.CurrentCaption = null;
            track.FormattedCaption = null;
            track.CurrentSegmentEnd = 0f;
            HideOverheadLabel(track);
        }

        private void HideOverheadLabel(OverheadTrack track)
        {
            // The label is private to this track. Preserve the rendered text
            // when leaving range so returning mid-caption needs no rewrite.
            if (track == null)
                return;
            if (track.Renderer != null)
                track.Renderer.enabled = false;
            if (track.ShadowRenderer != null)
                track.ShadowRenderer.enabled = false;
        }

        private void DestroyOverheadLabel(OverheadTrack track)
        {
            if (track == null)
                return;
            HideOverheadLabel(track);
            if (track.Root != null)
                UnityEngine.Object.Destroy(track.Root);
            track.Root = null;
            track.Mesh = null;
            track.ShadowMesh = null;
            track.Renderer = null;
            track.ShadowRenderer = null;
        }

        private void ClearOverheadTracks()
        {
            for (int i = 0; i < overheadTracks.Count; i++)
                DestroyOverheadLabel(overheadTracks[i]);
            overheadTracks.Clear();
        }
    }
}
