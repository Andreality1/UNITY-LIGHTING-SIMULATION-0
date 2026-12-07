using UnityEditor;
using UnityEngine;

// Inspector of every lighting material asset (Dielectric, Conductor, Transmissive): the material's own values and results
// first, then the Capabilities (Emission, Clearcoat), each off by default, and what they calculate.
[CustomEditor(typeof(MaterialBase_LIGHTING_SIMULATION_0), true)]
public class MaterialInspector_LIGHTING_SIMULATION_0 : Editor
{
    private static readonly string[] CapabilityFields = { "emission", "clearcoat", "capabilityResults" };

    public override void OnInspectorGUI()
    {
        serializedObject.Update();
        DrawPropertiesExcluding(serializedObject, CapabilityFields);

        EditorGUILayout.Space(8.0f);
        EditorGUILayout.LabelField("Capabilities (each off by default)", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(serializedObject.FindProperty("emission"), new GUIContent("Emission"), true);
        EditorGUILayout.PropertyField(serializedObject.FindProperty("clearcoat"), new GUIContent("Clearcoat"), true);
        EditorGUILayout.PropertyField(serializedObject.FindProperty("capabilityResults"), new GUIContent("Capability Results (calculated)"), true);

        serializedObject.ApplyModifiedProperties();
    }
}
