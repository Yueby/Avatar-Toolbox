using UnityEditor;
using UnityEngine;
using Yueby.Tools.AvatarToolbox.MaterialPreset;

namespace Yueby.Tools.AvatarToolbox.MaterialPreset.Editor
{
    [CustomEditor(typeof(MaterialPresetManager))]
    public class MaterialPresetCustomEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            // Open Window Button
            if (GUILayout.Button("Open Editor Window", GUILayout.Height(30)))
            {
                // 传入被检视的实例，而不是依赖当前选择（多选 / 锁定 Inspector 时选择可能不是它）
                MaterialPresetEditorWindow.ShowWindow((MaterialPresetManager)target);
            }

            EditorGUILayout.Space();

            // Default Inspector
            DrawDefaultInspector();
        }
    }
}

