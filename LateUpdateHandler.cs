using System.Collections.Generic;
using UnityEngine;

namespace MWC_Localization_Core
{
    // Keep the full surface list in the mod for scene resets and reloads.
    // Only unfinished work belongs in LateUpdate.
    public class LateUpdateHandler : MonoBehaviour
    {
        private sealed class Pending
        {
            public ITranslationSurface Surface;
            public float NextTick;
            public float Interval;
        }

        private readonly List<Pending> pending = new List<Pending>(8);
        private int gameLevel;
        private FsmGuiTranslator.PartnameLayoutHelper pendingLayout;
        private bool awake;

        public void Initialize(List<ITranslationSurface> surfaces)
        {
            pending.Clear();
            pendingLayout = null;
            gameLevel = Application.loadedLevel;
            int slowIndex = 0;
            foreach (var surface in surfaces)
            {
                if (surface is FsmGuiTranslator gui) gui.BindLayoutDriver(this);
                var cadence = surface.Cadence;
                float offset = cadence == SurfaceCadence.Slow
                    ? slowIndex++ * LocalizationConstants.ARRAY_MONITOR_STEP_INTERVAL : 0f;
                if (surface.IsComplete)
                    LogRetired(surface);
                else if (cadence != SurfaceCadence.OncePerScene)
                    Schedule(surface, cadence, offset);
            }
            UpdateEnabled();
        }

        // Settings may change while the driver is asleep. Leave other deadlines intact.
        internal void RefreshSurface(ITranslationSurface surface)
        {
            for (int i = 0; i < pending.Count; i++)
            {
                if (pending[i].Surface != surface) continue;
                if (surface.IsComplete)
                {
                    pending.RemoveAt(i);
                    UpdateEnabled();
                }
                return;
            }
            if (!surface.IsComplete && surface.Cadence != SurfaceCadence.OncePerScene)
            {
                Schedule(surface, surface.Cadence, 0f);
                SetAwake(true);
            }
        }

        private void Schedule(ITranslationSurface surface, SurfaceCadence cadence, float offset)
        {
            float interval = 0f;
            switch (cadence)
            {
                case SurfaceCadence.Slow: interval = LocalizationConstants.ARRAY_MONITOR_INTERVAL; break;
                case SurfaceCadence.Medium: interval = LocalizationConstants.CHAT_MONITOR_INTERVAL; break;
                case SurfaceCadence.Fast: interval = LocalizationConstants.FSM_SOURCE_POLL_INTERVAL; break;
            }
            pending.Add(new Pending { Surface = surface, NextTick = Time.time + offset, Interval = interval });
        }

        internal void RequestLayout(FsmGuiTranslator.PartnameLayoutHelper helper)
        {
            pendingLayout = helper;
            if (!awake) SetAwake(true);
        }

        private void LateUpdate()
        {
            if (Application.loadedLevel != gameLevel) return;

            float now = Time.time;
            for (int i = 0; i < pending.Count; i++)
            {
                Pending item = pending[i];
                if (now < item.NextTick) continue;

                var surface = item.Surface;
                int translated = surface.MonitorTick(Time.deltaTime);
                if (translated > 0 && item.Interval > 0f)
                    CoreConsole.Print($"[LateUpdateHandler] {surface.Name}: traduziu {translated} item(ns)");

                if (surface.IsComplete)
                {
                    LogRetired(surface);
                    pending.RemoveAt(i--);
                    if (pending.Count == 0 && pendingLayout == null) UpdateEnabled();
                }
                else if (item.Interval > 0f)
                    item.NextTick = now + item.Interval;
            }

            // One layout read after the last HUD write. Stay awake for one quiet
            // frame to avoid toggling the component on every continuous request.
            if (pendingLayout != null)
            {
                var helper = pendingLayout;
                pendingLayout = null;
                helper.RefreshSafely();
            }
            else if (pending.Count == 0 && awake)
                SetAwake(false);
        }

        private static void LogRetired(ITranslationSurface surface)
        {
            CoreConsole.Print($"[LateUpdateHandler] {surface.Name} concluído; aposentando");
        }

        private void UpdateEnabled()
        {
            SetAwake(pending.Count != 0 || pendingLayout != null);
            if (!awake)
                CoreConsole.Print("[LateUpdateHandler] Sem tarefas pendentes, agendador desativado");
        }

        private void SetAwake(bool value)
        {
            awake = value;
            enabled = value;
        }

        public void ClearCache()
        {
            pendingLayout = null;
            SetAwake(false);
            pending.Clear();
        }
    }
}
