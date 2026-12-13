using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Plays Portuguese transcript segments in sync with selected game audio clips.
    /// Segment data lives in expanded_subtitles.txt; only AudioSources whose
    /// clip or GameObject name occurs in that file are monitored after the one-time scan.
    /// </summary>
    public sealed class ExpandedAudioSubtitleSurface : ITranslationSurface
    {
        private const string SubtitlePath = "GUI/Indicators/Subtitles";
        private const string SubtitleShadowName = "Shadow";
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
        private readonly HashSet<string> objectPathNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> dynamicSourcePaths = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> overheadClipTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> overheadObjectTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Only MasterAudio owns the state of a variation. Unknown or externally
        // played sources stay on the direct path, even when their group is idle.
        private sealed class Voice
        {
            public AudioSource Source;
            public SoundGroupVariation Variation;
            public int Priority;
            public bool Dynamic;
        }

        private sealed class VoiceGroup
        {
            public MasterAudioGroup Group;
            public readonly List<Voice> Voices = new List<Voice>();
            public int NextProbe;
        }

        private readonly List<VoiceGroup> groups = new List<VoiceGroup>();
        private readonly List<Voice> directSources = new List<Voice>();
        private readonly List<Voice> playing = new List<Voice>();
        private readonly List<AudioListener> activeListeners = new List<AudioListener>();
        private readonly List<OverheadTrack> overheadTracks = new List<OverheadTrack>();
        private readonly Func<bool> isEnabled;
        private int lastListenerScanFrame = -1;

        private string assetsFolder;
        private TextMeshTranslator translator;
        private TextMesh subtitleMesh;
        private TextMesh shadowMesh;
        private AudioSource currentSource;
        private AudioClip currentClip;
        private bool currentSourceIsDynamic;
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
        public bool IsComplete { get { return groups.Count == 0 && directSources.Count == 0; } }

        public void Initialize(TranslationContext ctx)
        {
            assetsFolder = ctx != null ? ctx.AssetsFolder : null;
            translator = ctx != null ? ctx.Translator : null;
            ClearTranslations();
            warnedMissingFile = false;
            warnedMissingHud = false;
        }

        public int InitialPass()
        {
            if (!IsEnabled())
            {
                if (subtitleDataLoaded) ClearTranslations();
                return 0;
            }

            if (Application.loadedLevelName != "GAME") return 0;
            LoadSubtitleData();
            if (clipSubtitles.Count == 0 && objectSubtitles.Count == 0)
                return 0;

            // Keep the early and post-load scans, so late audio sources remain eligible.
            BindSubtitleMeshes();
            RefreshAudioListeners();
            ScanAudioSources();
            return 0;
        }

        public int MonitorTick(float deltaTime)
        {
            if (currentSegments != null && (currentSource == null ||
                currentSource.clip != currentClip || !IsSourceAudibleToPlayer(currentSource)))
                StopCurrentTrack();

            UpdateTracks();

            if (currentSource == null || currentSegments == null || currentSegments.Count == 0)
                return 0;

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
            activeListeners.Clear();
            lastListenerScanFrame = -1;
            ClearOverheadTracks();
            subtitleMesh = null;
            shadowMesh = null;
        }

        public void ClearTranslations()
        {
            Reset();
            clipSubtitles.Clear();
            objectSubtitles.Clear();
            objectPathNames.Clear();
            dynamicSourcePaths.Clear();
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
            string[] lines = TranslationFileParser.ReadLines(path);
            if (lines == null) return 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line) || line.Trim().Length == 0)
                    continue;

                if (line.TrimStart().StartsWith("#", StringComparison.Ordinal))
                    continue;

                if (line.StartsWith("DYNAMIC|", StringComparison.Ordinal))
                {
                    string sourcePath = line.Substring("DYNAMIC|".Length).Trim();
                    if (sourcePath.Length > 0)
                        dynamicSourcePaths.Add(sourcePath);
                    continue;
                }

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
                    || float.IsNaN(timestamp) || float.IsInfinity(timestamp)
                    || float.IsNaN(duration) || float.IsInfinity(duration)
                    || timestamp < 0f || duration < 0f || fields[4].Length == 0)
                {
                    CoreConsole.Warning("[ExpandedAudioSubtitleSurface] Linha " + (i + 1) + " inválida em expanded_subtitles.txt");
                    continue;
                }

                Dictionary<string, List<SubtitleSegment>> destination = targetType == "CLIP" ? clipSubtitles : objectSubtitles;
                int lastSlash = targetName.LastIndexOf('/');
                if (targetType == "OBJECT" && lastSlash >= 0)
                    objectPathNames.Add(targetName.Substring(lastSlash + 1));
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

                // The scene pass skips empty TextMeshes. Bind the font before the first caption.
                translator?.ApplyFontOnly(subtitleMesh, SubtitlePath);
                translator?.ApplyFontOnly(shadowMesh, SubtitlePath + "/" + SubtitleShadowName);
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
                bool dynamicSource = dynamicSourcePaths.Count > 0 &&
                    dynamicSourcePaths.Contains(LocalizationUtils.GetGameObjectPath(source.gameObject));
                if (!dynamicSource && !TryResolveScript(source, out _)) continue;

                var voice = new Voice { Source = source, Priority = count++, Dynamic = dynamicSource };
                if (dynamicSource)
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

            CoreConsole.Print("[ExpandedAudioSubtitleSurface] Fontes de áudio monitoradas: " + count);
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
                else if (IsSourcePlayingAudibly(voice.Source) && TryResolveScript(voice.Source, out _))
                    AddPlaying(voice);
            }

            float fraction = Math.Min(1f, Time.unscaledDeltaTime * 10f);
            for (int i = groups.Count - 1; i >= 0; i--)
            {
                VoiceGroup group = groups[i];
                var voices = group.Voices;
                bool missing = group.Group == null;
                bool active = !missing && group.Group.ActiveVoices > 0;
                int probes = missing ? voices.Count : Math.Max(1, (int)Math.Ceiling(voices.Count * fraction));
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
            while (at > 0 && ComesBefore(voice, playing[at - 1])) at--;
            playing.Insert(at, voice);
        }

        private static bool ComesBefore(Voice candidate, Voice other)
        {
            return candidate.Dynamic == other.Dynamic
                ? candidate.Priority < other.Priority : !candidate.Dynamic;
        }

        private void RefreshAudioListeners()
        {
            lastListenerScanFrame = Time.frameCount;
            activeListeners.Clear();
            AudioListener[] listeners = Resources.FindObjectsOfTypeAll<AudioListener>();
            for (int i = 0; i < listeners.Length; i++)
            {
                AudioListener listener = listeners[i];
                if (listener != null && listener.isActiveAndEnabled
                    && listener.gameObject != null && listener.gameObject.activeInHierarchy)
                    activeListeners.Add(listener);
            }
        }

        private bool IsSourceAudibleToPlayer(AudioSource source)
        {
            // Overhead labels follow the source
            // and are hidden beyond 7 m, but a playing clip remains tracked so it
            // can appear if the player approaches before playback ends.
            return IsSourcePlayingAudibly(source) && (IsOverheadSource(source) || IsSourceInRange(source));
        }

        private static bool IsSourcePlayingAudibly(AudioSource source)
        {
            if (source == null || !source.isActiveAndEnabled || !source.isPlaying)
                return false;

            GameObject owner = source.gameObject;
            return owner != null && owner.activeInHierarchy && !source.mute
                && !(source.volume < MinimumAudibleSourceVolume || AudioListener.pause
                    || AudioListener.volume < MinimumAudibleSourceVolume);
        }

        private bool IsSourceInRange(AudioSource source)
        {
            if (source.spatialBlend <= 0.01f) return true;

            // Some 3D clips carry far beyond conversation distance.
            float range = source.maxDistance;
            if (range <= 0f || range > MaxSubtitleDistance)
                range = MaxSubtitleDistance;
            float rangeSquared = range * range;
            Vector3 sourcePosition = source.transform.position;

            // Multiple 3D sources can ask for a listener in the same frame.
            if (activeListeners.Count == 0 && lastListenerScanFrame != Time.frameCount)
                RefreshAudioListeners();

            for (int i = activeListeners.Count - 1; i >= 0; i--)
            {
                AudioListener listener = activeListeners[i];
                if (listener == null || !listener.isActiveAndEnabled
                    || listener.gameObject == null || !listener.gameObject.activeInHierarchy)
                {
                    activeListeners.RemoveAt(i);
                    continue;
                }

                if ((sourcePosition - listener.transform.position).sqrMagnitude <= rangeSquared)
                    return true;
            }

            return false;
        }

        private bool IsOverheadSource(AudioSource source)
        {
            if (source == null || (overheadClipTargets.Count == 0 && overheadObjectTargets.Count == 0))
                return false;

            if (overheadClipTargets.Count != 0)
            {
                AudioClip clip = source.clip;
                if (clip != null && overheadClipTargets.Contains(clip.name))
                    return true;
            }
            if (overheadObjectTargets.Count == 0) return false;
            GameObject owner = source.gameObject;
            return owner != null && overheadObjectTargets.Contains(owner.name);
        }

        private bool TryResolveScript(AudioSource source, out List<SubtitleSegment> script)
        {
            script = null;
            if (source == null)
                return false;

            if (objectSubtitles.Count != 0)
            {
                GameObject owner = source.gameObject;
                // Check a full path only for names targeted by a path-based script.
                // Other sources keep the cheaper name/clip lookup.
                if (owner != null && objectPathNames.Contains(owner.name)
                    && objectSubtitles.TryGetValue(LocalizationUtils.GetGameObjectPath(owner), out script))
                    return true;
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

            // An OBJECT source without an assigned clip ends when playback stops.
            return float.PositiveInfinity;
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
            currentSourceIsDynamic = false;
            currentSegments = null;
            nextSegmentIndex = 0;
            lastAudioTime = -1f;
        }

        private void UpdateTracks()
        {
            bool hasOverhead = overheadClipTargets.Count != 0 || overheadObjectTargets.Count != 0;
            if (!hasOverhead && currentSource != null && !currentSourceIsDynamic) return;

            for (int i = overheadTracks.Count - 1; i >= 0; i--)
            {
                OverheadTrack track = overheadTracks[i];
                if (track.Source == null || track.Source.clip != track.Clip ||
                    !IsSourceAudibleToPlayer(track.Source))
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
                bool overhead = hasOverhead && IsOverheadSource(source);
                bool hudBusy = currentSource != null && (!currentSourceIsDynamic || voice.Dynamic);
                if (overhead ? FindOverheadTrack(source) != null : hudBusy || !IsSourceInRange(source))
                    continue;

                if (!TryResolveScript(source, out var script) || script.Count == 0) continue;
                if (overhead)
                {
                    overheadTracks.Add(new OverheadTrack { Source = source, Clip = source.clip, Segments = script });
                    continue;
                }

                StopCurrentTrack();
                currentSource = source;
                currentClip = source.clip;
                currentSourceIsDynamic = voice.Dynamic;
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
                track.FormattedCaption = WrapOverheadText("\"" + track.CurrentCaption + "\"", OverheadSingleLineMaxChars);

            string formatted = track.FormattedCaption;
            if (track.Mesh.text != formatted)
                track.Mesh.text = formatted;
            if (track.ShadowMesh != null && track.ShadowMesh.text != formatted)
                track.ShadowMesh.text = formatted;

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

            track.Root = new GameObject("MSC_Localization_OverheadSubtitle");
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
            if (track == null)
                return;
            if (track.Renderer != null)
                track.Renderer.enabled = false;
            if (track.ShadowRenderer != null)
                track.ShadowRenderer.enabled = false;
            if (track.Mesh != null)
                track.Mesh.text = string.Empty;
            if (track.ShadowMesh != null)
                track.ShadowMesh.text = string.Empty;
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
