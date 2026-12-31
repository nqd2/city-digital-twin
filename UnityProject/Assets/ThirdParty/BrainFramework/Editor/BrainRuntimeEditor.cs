using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace BrainFrameWork
{
    [CustomEditor(typeof(BrainRuntime))]
    public sealed class BrainRuntimeEditor : Editor
    {
        private static readonly Type[] ScopeTypes = FindTypes<BrainScope>();
        private static readonly Type[] BrainTypes = FindTypes<Brain>();
        private static readonly Type[] SelectorTypes = FindTypes<BrainSelector>();

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            var scopes = serializedObject.FindProperty("configuredScopes");

            if (scopes == null)
            {
                EditorGUILayout.HelpBox(
                    "BrainRuntime needs a serialized field named configuredScopes.",
                    MessageType.Error);
                return;
            }

            using (new EditorGUI.DisabledScope(EditorApplication.isPlaying))
            {
                DrawList(scopes, "Scopes", "Scope", ScopeTypes, DrawScopeFields);
            }

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawScopeFields(SerializedProperty scope)
        {
            var scopeType = scope.managedReferenceValue.GetType();

            // CombatScope có thể kế thừa ConfiguredBrainScope<,> gián tiếp.
            while (scopeType != null &&
                   (!scopeType.IsGenericType ||
                    scopeType.GetGenericTypeDefinition() != typeof(ConfiguredBrainScope<,>)))
            {
                scopeType = scopeType.BaseType;
            }

            if (scopeType == null)
            {
                EditorGUILayout.HelpBox(
                    "The scope must derive from ConfiguredBrainScope<TObservation, TResult>.",
                    MessageType.Error);
                return;
            }

            var arguments = scopeType.GetGenericArguments();
            var brainBase = typeof(Brain<,>).MakeGenericType(arguments);
            var selectorBase = typeof(BrainSelector<>).MakeGenericType(arguments[0]);

            DrawFields(scope, field =>
            {
                switch (field.name)
                {
                    case "brains":
                        DrawList(
                            field, "Brains", "Brain",
                            BrainTypes.Where(brainBase.IsAssignableFrom),
                            DrawDefaultFields);
                        break;

                    case "selector":
                        DrawReference(
                            field, "Selector",
                            SelectorTypes.Where(selectorBase.IsAssignableFrom),
                            DrawDefaultFields);
                        break;

                    default:
                        EditorGUILayout.PropertyField(field, true);
                        break;
                }
            });
        }

        private void DrawList(
            SerializedProperty list,
            string heading,
            string itemLabel,
            System.Collections.Generic.IEnumerable<Type> types,
            Action<SerializedProperty> drawFields)
        {
            EditorGUILayout.LabelField(heading, EditorStyles.boldLabel);

            using (new EditorGUI.IndentLevelScope())
            {
                for (int i = 0; i < list.arraySize; i++)
                {
                    var item = list.GetArrayElementAtIndex(i);

                    using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                    {
                        DrawReference(item, $"{itemLabel} {i + 1}", types, drawFields);

                        if (GUILayout.Button("Remove"))
                        {
                            item.managedReferenceValue = null;
                            list.DeleteArrayElementAtIndex(i);
                            serializedObject.ApplyModifiedProperties();
                            GUIUtility.ExitGUI();
                        }
                    }
                }

                if (GUILayout.Button($"Add {itemLabel}"))
                {
                    int index = list.arraySize;
                    list.arraySize++;
                    list.GetArrayElementAtIndex(index).managedReferenceValue = null;
                    serializedObject.ApplyModifiedProperties();
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void DrawReference(
            SerializedProperty property,
            string label,
            System.Collections.Generic.IEnumerable<Type> types,
            Action<SerializedProperty> drawFields)
        {
            var currentType = property.managedReferenceValue?.GetType();
            var buttonLabel = new GUIContent(currentType?.Name ?? "None");

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(label);

                if (GUILayout.Button(buttonLabel, EditorStyles.popup))
                    ShowTypeMenu(property, currentType, types);
            }

            if (currentType != null)
            {
                using (new EditorGUI.IndentLevelScope())
                    drawFields(property);
            }
        }

        private void ShowTypeMenu(
            SerializedProperty property,
            Type currentType,
            System.Collections.Generic.IEnumerable<Type> types)
        {
            var menu = new GenericMenu();
            var inspectedTarget = serializedObject.targetObject;
            string propertyPath = property.propertyPath;

            void AddChoice(string label, Type type)
            {
                menu.AddItem(new GUIContent(label), type == currentType, () =>
                {
                    if (inspectedTarget == null || type == currentType)
                        return;

                    var editedObject = new SerializedObject(inspectedTarget);
                    editedObject.Update();

                    var editedProperty = editedObject.FindProperty(propertyPath);
                    if (editedProperty == null)
                        return;

                    editedProperty.managedReferenceValue =
                        type == null ? null : Activator.CreateInstance(type);

                    editedObject.ApplyModifiedProperties();
                });
            }

            AddChoice("None", null);

            foreach (var type in types)
                AddChoice(type.FullName ?? type.Name, type);

            menu.ShowAsContext();
        }

        private static void DrawDefaultFields(SerializedProperty parent)
        {
            DrawFields(parent, field => EditorGUILayout.PropertyField(field, true));
        }

        private static void DrawFields(
            SerializedProperty parent,
            Action<SerializedProperty> drawField)
        {
            var child = parent.Copy();
            var end = child.GetEndProperty();

            if (!child.NextVisible(true))
                return;

            while (!SerializedProperty.EqualContents(child, end) &&
                   child.depth == parent.depth + 1)
            {
                drawField(child.Copy());

                if (!child.NextVisible(false))
                    break;
            }
        }

        private static Type[] FindTypes<T>()
        {
            return TypeCache.GetTypesDerivedFrom<T>()
                .Where(type => type.IsClass &&
                               !type.IsAbstract &&
                               !type.IsGenericType &&
                               type.IsDefined(typeof(SerializableAttribute), false) &&
                               type.GetConstructor(Type.EmptyTypes) != null)
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .ToArray();
        }
    }
}