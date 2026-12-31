using System;
using System.Collections.Generic;
using UnityEngine;

namespace MSC_Localization_Core
{
    /// <summary>
    /// Stores original TextMesh state before adjustment
    /// </summary>
    public struct OriginalTextMeshState
    {
        public Vector3 LocalPosition;
        public float CharacterSize;
        public float LineSpacing;
        public float WidthScale;

        public OriginalTextMeshState(TextMesh textMesh)
        {
            LocalPosition = textMesh.transform.localPosition;
            CharacterSize = textMesh.characterSize;
            LineSpacing = textMesh.lineSpacing;
            WidthScale = textMesh.transform.localScale.x;
        }
    }

    /// <summary>
    /// Represents a position adjustment rule with path matching conditions
    /// Supports Contains, EndsWith, StartsWith, and negation (!Contains)
    /// </summary>
    public class TextAdjustment
    {
        public List<PathCondition> Conditions { get; private set; } = new List<PathCondition>();
        public Vector3 Offset { get; private set; }
        public float? FontSize { get; private set; }
        public float? LineSpacing { get; private set; }
        public float? WidthScale { get; private set; }

        // Presence also marks the mesh as adjusted, so the early and late passes cannot stack offsets.
        private readonly Dictionary<TextMesh, OriginalTextMeshState> originalStates = new Dictionary<TextMesh, OriginalTextMeshState>();

        /// <summary>
        /// True when any condition is GameObjectEquals — the adjustment targets a parent
        /// GameObject transform rather than individual TextMesh components.
        /// Set automatically during ParseConditions.
        /// </summary>
        internal bool TargetsGameObject { get; private set; }

        private readonly Dictionary<GameObject, Vector3> originalGOPositions = new Dictionary<GameObject, Vector3>();

        public TextAdjustment(string conditionsString, Vector3 offset, float? fontSize = null, float? lineSpacing = null, float? widthScale = null)
        {
            Offset = offset;
            FontSize = fontSize;
            LineSpacing = lineSpacing;
            WidthScale = widthScale;
            // A malformed restriction must never widen the match to the remaining conditions.
            if (!ParseConditions(conditionsString))
            {
                Conditions.Clear();
                TargetsGameObject = false;
            }
        }

        /// <summary>
        /// Apply position offset to a parent GameObject. No-op if already applied.
        /// Only uses the Offset; FontSize/LineSpacing/WidthScale are TextMesh-specific.
        /// </summary>
        /// <returns>True if the adjustment was applied</returns>
        public bool ApplyToGameObject(GameObject go)
        {
            if (go == null || originalGOPositions.ContainsKey(go))
                return false;

            var transform = go.transform;
            var position = transform.localPosition;
            originalGOPositions[go] = position;
            transform.localPosition = position + Offset;
            return true;
        }

        internal bool IsApplied(TextMesh textMesh) => originalStates.ContainsKey(textMesh);

        /// <summary>
        /// Apply position adjustment to TextMesh if not already adjusted
        /// </summary>
        /// <returns>True if adjustment was applied, false if already adjusted</returns>
        public bool ApplyAdjustment(TextMesh textMesh)
        {
            if (textMesh == null || IsApplied(textMesh))
                return false;

            var original = new OriginalTextMeshState(textMesh);
            originalStates.Add(textMesh, original);
            textMesh.transform.localPosition = original.LocalPosition + Offset;

            // Apply font size if specified
            if (FontSize.HasValue)
            {
                textMesh.characterSize = FontSize.Value;
            }

            // Apply line spacing if specified
            if (LineSpacing.HasValue)
            {
                textMesh.lineSpacing = LineSpacing.Value;
            }

            // Apply width scale if specified (scales X axis to make text wider/narrower)
            if (WidthScale.HasValue)
            {
                Vector3 scale = textMesh.transform.localScale;
                scale.x = WidthScale.Value;
                textMesh.transform.localScale = scale;
            }

            return true;
        }

        /// <summary>
        /// Restore TextMesh to its original state before adjustment
        /// </summary>
        /// <returns>True if restored, false if no original state exists</returns>
        public bool RestoreOriginal(TextMesh textMesh)
        {
            if (textMesh == null || !originalStates.TryGetValue(textMesh, out var original))
                return false;

            Restore(textMesh, original);
            originalStates.Remove(textMesh);
            return true;
        }

        private static void Restore(TextMesh textMesh, OriginalTextMeshState originalState)
        {
            // Restore original values
            textMesh.transform.localPosition = originalState.LocalPosition;
            textMesh.characterSize = originalState.CharacterSize;
            textMesh.lineSpacing = originalState.LineSpacing;

            Vector3 scale = textMesh.transform.localScale;
            scale.x = originalState.WidthScale;
            textMesh.transform.localScale = scale;
        }

        /// <summary>
        /// Clear the cache of adjusted TextMesh objects and restore all to original state
        /// Useful for F8 reload functionality.
        /// </summary>
        public void ClearCache()
        {
            // Restore all adjusted TextMeshes to their original state before clearing
            foreach (var entry in originalStates)
            {
                if (entry.Key != null)
                    Restore(entry.Key, entry.Value);
            }
            originalStates.Clear();

            // Restore adjusted GameObjects
            foreach (var entry in originalGOPositions)
            {
                if (entry.Key != null)
                    entry.Key.transform.localPosition = entry.Value;
            }
            originalGOPositions.Clear();
        }

        /// <summary>
        /// Parse condition string (e.g., "Contains(GUI/HUD) & EndsWith(/HUDLabel)")
        /// </summary>
        private bool ParseConditions(string conditionsString)
        {
            if (string.IsNullOrEmpty(conditionsString)) return false;
            foreach (string part in conditionsString.Split('&'))
            {
                string text = part.Trim();
                bool negate = text.StartsWith("!", StringComparison.Ordinal);
                if (negate) text = text.Substring(1).TrimStart();

                int start = text.IndexOf('(');
                if (start <= 0 || !text.EndsWith(")", StringComparison.Ordinal)) return false;
                string value = text.Substring(start + 1, text.Length - start - 2);
                if (value.Trim().Length == 0) return false;

                // Game paths can include "(Clone)". A stray ')' may instead hide a missing '&'.
                int depth = 0;
                foreach (char c in value)
                {
                    if (c == '(') depth++;
                    if (c == ')' && --depth < 0) return false;
                }
                if (depth != 0) return false;

                ConditionType type;
                switch (text.Substring(0, start))
                {
                    case "Contains": type = ConditionType.Contains; break;
                    case "EndsWith": type = ConditionType.EndsWith; break;
                    case "StartsWith": type = ConditionType.StartsWith; break;
                    case "Equals": type = ConditionType.Equals; break;
                    case "GameObjectEquals":
                        if (negate || TargetsGameObject) return false;
                        type = ConditionType.GameObjectEquals;
                        TargetsGameObject = true;
                        break;
                    default: return false;
                }
                Conditions.Add(new PathCondition(type, value, negate));
            }
            return true;
        }

        /// <summary>
        /// Check if the given path matches all conditions
        /// </summary>
        public bool Matches(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            foreach (PathCondition condition in Conditions)
            {
                if (!condition.Evaluate(path))
                    return false;
            }

            return Conditions.Count > 0; // At least one condition must exist
        }
    }

    /// <summary>
    /// Represents a single path matching condition
    /// </summary>
    public class PathCondition
    {
        public ConditionType Type { get; private set; }
        public string Value { get; private set; }
        public bool Negate { get; private set; }

        public PathCondition(ConditionType type, string value, bool negate = false)
        {
            Type = type;
            Value = value;
            Negate = negate;
        }

        /// <summary>
        /// Evaluate if the path satisfies this condition
        /// </summary>
        public bool Evaluate(string path)
        {
            bool result = false;

            switch (Type)
            {
                case ConditionType.Contains:
                    result = path.Contains(Value);
                    break;

                case ConditionType.EndsWith:
                    result = path.EndsWith(Value, StringComparison.Ordinal);
                    break;

                case ConditionType.StartsWith:
                    result = path.StartsWith(Value, StringComparison.Ordinal);
                    break;

                case ConditionType.Equals:
                    result = path == Value;
                    break;

                case ConditionType.GameObjectEquals:
                    result = path == Value;
                    break;
            }

            // Apply negation if needed
            return Negate ? !result : result;
        }
    }

    /// <summary>
    /// Types of path matching conditions
    /// </summary>
    public enum ConditionType
    {
        Contains,
        EndsWith,
        StartsWith,
        Equals,
        /// <summary>
        /// Targets a parent GameObject by exact path instead of a TextMesh.
        /// Adjustments applied via this type go to the GameObject transform directly.
        /// </summary>
        GameObjectEquals
    }
}
