using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Unity.Netcode.Tests;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using UnityEngine.UIElements.TestFramework;
using Object = UnityEngine.Object;

namespace Unity.Netcode.Editor.Tests.UI.Inspection
{
    class GhostObjectEditorTests : UITestFixture
    {
        NetCodeTestWorld m_TestWorld;
        GhostObject m_Ghost;
        GhostObjectEditor m_Editor;
        VisualElement m_InspectorRoot;
        NetcodeConfig m_PreviousGlobalConfig;
        NetcodeConfig m_TempConfig;
        bool m_SwappedGlobalConfig;

        [SetUp]
        public void SetUp()
        {
            m_TestWorld = new NetCodeTestWorld();
            m_Ghost = CreateGhostPrefab("GhostObjectEditorTestTarget");
        }

        static GhostObject CreateGhostPrefab(string name, bool withRigidbody = false)
        {
            var go = new GameObject(name);
            if (withRigidbody)
                go.AddComponent<Rigidbody>();
            go.AddComponent<GhostObject>();
            var prefab = SubSceneHelper.CreatePrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, go);
            Object.DestroyImmediate(go);
            return prefab.GetComponent<GhostObject>();
        }

        [TearDown]
        public void TearDown()
        {
            if (m_SwappedGlobalConfig)
            {
                Hybrid.NetcodeClientAndServerSettings.instance.GlobalNetcodeConfig = m_PreviousGlobalConfig;
                Object.DestroyImmediate(m_TempConfig);
                m_TempConfig = null;
                m_SwappedGlobalConfig = false;
            }
            if (m_Editor != null)
            {
                Object.DestroyImmediate(m_Editor);
                m_Editor = null;
            }
            m_Ghost = null;
            m_InspectorRoot = null;
            rootVisualElement.Clear();
            Undo.ClearAll();
            AssetDatabase.DeleteAsset(NetCodeTestWorld.k_GeneratedFolderBasePath.TrimEnd('/'));
            AssetDatabase.Refresh();
            m_TestWorld.Dispose();
            m_TestWorld = null;
            GhostAuthoringInspectionComponent.forceBake = false;
            GhostComponentAnalytics.s_BufferWithoutEditorAnalytics = false;
            Unity.Netcode.Analytics.NetCodeAnalytics.ClearGhostComponents();
        }

        NetcodeConfig UseTempGlobalConfig(NetcodeConfig.HostWorldMode hostWorldMode, NetcodeConfig.PartialTickMode partialTickMode)
        {
            var settings = Hybrid.NetcodeClientAndServerSettings.instance;
            if (!m_SwappedGlobalConfig)
                m_PreviousGlobalConfig = settings.GlobalNetcodeConfig;
            else
                Object.DestroyImmediate(m_TempConfig);
            m_SwappedGlobalConfig = true;
            m_TempConfig = ScriptableObject.CreateInstance<NetcodeConfig>();
            m_TempConfig.hideFlags = HideFlags.DontSave;
            m_TempConfig.HostWorldModeSelection = hostWorldMode;
            m_TempConfig.PartialTickModeSelection = partialTickMode;
            settings.GlobalNetcodeConfig = m_TempConfig;
            return m_TempConfig;
        }

        void CreateInspector(params Object[] targets)
        {
            m_Editor = (GhostObjectEditor)UnityEditor.Editor.CreateEditor(targets.Length > 0 ? targets : new Object[] { m_Ghost });
            m_InspectorRoot = m_Editor.CreateInspectorGUI();
            m_InspectorRoot.Bind(m_Editor.serializedObject);
            rootVisualElement.Add(m_InspectorRoot);
            simulate.FrameUpdate();
        }

        void ModifyGhost(Action<GhostObject> modify)
        {
            modify(m_Ghost);
            EditorUtility.SetDirty(m_Ghost);
            m_Editor.serializedObject.Update();
            Settle();
        }

        // Value tracking and bindings poll on a timer, so advance time rather than a single frame.
        void Settle()
        {
            simulate.FrameUpdateMs(200);
            simulate.FrameUpdate();
        }

        PropertyField FindPropertyField(string propertyPath)
        {
            return m_InspectorRoot.Query<PropertyField>().Where(f => f.bindingPath == propertyPath).First();
        }

        static bool IsDisplayed(VisualElement element) => element.resolvedStyle.display != DisplayStyle.None;

        static bool IsVisible(VisualElement element)
        {
            for (var e = element; e != null; e = e.hierarchy.parent)
            {
                if (e.resolvedStyle.display == DisplayStyle.None)
                    return false;
            }
            return true;
        }

        static string BackingField(string propertyName) => $"<{propertyName}>k__BackingField";

        [Test]
        public void Inspector_ShowsGroupsInDesignOrder()
        {
            CreateInspector();

            var sections = m_InspectorRoot.Query<Foldout>(className: "ghost-object-inspector__section").ToList();
            Assert.That(sections.ConvertAll(s => s.name), Is.EqualTo(new[]
            {
                GhostObjectInspector.k_GeneralSectionName,
                GhostObjectInspector.k_PredictionSectionName,
                GhostObjectInspector.k_OptimizationSectionName,
                GhostObjectInspector.k_AdvancedSectionName,
            }));
            Assert.That(sections[0].text, Is.EqualTo("General"));
            Assert.That(sections[1].text, Is.EqualTo("Prediction and Interpolation"));
            Assert.That(sections[2].text, Is.EqualTo("Optimization"));
            Assert.That(sections[3].text, Is.EqualTo("Advanced"));
        }

        [Test]
        public void ImportanceDropdown_SelectingPreset_WritesPresetValue()
        {
            CreateInspector();
            var dropdown = m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_ImportanceDropdownName);
            var mediumIndex = dropdown.choices.FindIndex(c => c.StartsWith("Medium Importance"));
            Assume.That(mediumIndex, Is.GreaterThanOrEqualTo(0), "The default importance suggestions should contain a medium preset.");

            dropdown.index = mediumIndex;
            simulate.FrameUpdate();

            Assert.That(m_Ghost.Importance, Is.EqualTo(40));
            Assert.That(dropdown.value, Is.EqualTo("Medium Importance (40)"));
        }

        [Test]
        public void ImportanceDropdown_ShowsCategoryOfCurrentValue()
        {
            m_Ghost.Importance = 12;
            CreateInspector();

            var dropdown = m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_ImportanceDropdownName);
            Assert.That(dropdown.value, Is.EqualTo("Medium Importance (12)"));
        }

        [Test]
        public void SendRateDropdown_SelectingPreset_WritesSendRate()
        {
            CreateInspector();
            var dropdown = m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_SendRateDropdownName);
            Assume.That(dropdown.choices.Count, Is.GreaterThan(1));

            // The last choice sends every NetworkTickRate-th snapshot, i.e. once per second.
            dropdown.index = dropdown.choices.Count - 1;
            simulate.FrameUpdate();
            Assert.That(m_Ghost.MaxSendRate, Is.EqualTo(1));

            dropdown.index = 0;
            simulate.FrameUpdate();
            Assert.That(m_Ghost.MaxSendRate, Is.EqualTo(0), "The first choice sends every snapshot, which is MaxSendRate off.");
        }

        [Test]
        public void UseSingleBaseline_StaticOptimization_IsForcedOnAndDisabled()
        {
            CreateInspector();
            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_UseSingleBaselineToggleName);
            Assert.That(toggle.enabledSelf, Is.True);
            Assert.That(toggle.value, Is.False);

            ModifyGhost(g => g.OptimizationMode = GhostOptimizationMode.Static);

            Assert.That(toggle.enabledSelf, Is.False);
            Assert.That(toggle.value, Is.True);
            Assert.That(m_Ghost.UseSingleBaseline, Is.False, "Static mode must not overwrite the user's value.");
        }

        [Test]
        public void UseSingleBaseline_Toggle_WritesValue()
        {
            CreateInspector();
            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_UseSingleBaselineToggleName);

            toggle.value = true;
            simulate.FrameUpdate();

            Assert.That(m_Ghost.UseSingleBaseline, Is.True);
        }

        [Test]
        public void CustomizeSerializationToggle_AddsAndRemovesInspectionComponent()
        {
            CreateInspector();
            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_CustomizeSerializationToggleName);
            Assert.That(toggle.value, Is.False);

            toggle.value = true;
            Assert.That(m_Ghost.GetComponent<GhostAuthoringInspectionComponent>(), Is.Not.Null);

            toggle.value = false;
            Assert.That(m_Ghost.GetComponent<GhostAuthoringInspectionComponent>(), Is.Null);
        }

        [Test]
        public void ChangingASetting_ForcesInspectionRebake()
        {
            CreateInspector();
            GhostAuthoringInspectionComponent.forceBake = false;

            ModifyGhost(g => g.HasOwner = true);

            Assert.That(GhostAuthoringInspectionComponent.forceBake, Is.True);
        }

        [Test]
        public void ChangingParentReplication_ForcesInspectionRebake()
        {
            CreateInspector();
            GhostAuthoringInspectionComponent.forceBake = false;

            var property = m_Editor.serializedObject.FindProperty(BackingField(nameof(GhostObject.ParentReplication)));
            property.boolValue = !property.boolValue;
            m_Editor.serializedObject.ApplyModifiedProperties();
            Settle();

            Assert.That(GhostAuthoringInspectionComponent.forceBake, Is.True, "Parent Replication adds a ParentingData component, so the preview must rebake.");
        }

        [Test]
        public void ChangingGhostObjectOnlySetting_RecordsAnalytics()
        {
            GhostComponentAnalytics.s_BufferWithoutEditorAnalytics = true;
            CreateInspector();
            Unity.Netcode.Analytics.NetCodeAnalytics.ClearGhostComponents();

            var property = m_Editor.serializedObject.FindProperty(BackingField(nameof(GhostObject.DelaySpawning)));
            property.boolValue = true;
            m_Editor.serializedObject.ApplyModifiedProperties();
            Settle();

            var entries = Unity.Netcode.Analytics.NetCodeAnalytics.RetrieveGhostComponents();
            var index = Array.FindIndex(entries, e => e.id == m_Ghost.prefabId);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), "Changing a GhostObject-only field must record the ghost's analytics.");
            var entry = entries[index];
            Assert.That(entry.isGhostObject, Is.True);
            Assert.That(entry.delaySpawning, Is.True);
        }

        List<HelpBox> FindAuthoringErrors()
        {
            return m_InspectorRoot.Query<HelpBox>().Where(h => h.messageType == HelpBoxMessageType.Error && h.parent == m_InspectorRoot).ToList();
        }

        [Test]
        public void ChildOfPlainSceneObject_ShowsBothAuthoringErrors()
        {
            // The scene-authored check skips unsaved scenes, and a new additive scene can't be created next to an untitled one.
            var scenePath = NetCodeTestWorld.k_GeneratedFolderBasePath + "AuthoringErrors.unity";
            System.IO.File.WriteAllText(scenePath, "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            AssetDatabase.ImportAsset(scenePath);
            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                var parent = new GameObject("PlainParent");
                SceneManager.MoveGameObjectToScene(parent, scene);
                var child = new GameObject("GhostChild");
                child.transform.SetParent(parent.transform);
                LogAssert.Expect(LogType.Error, new Regex("authored directly into a scene"));
                m_Ghost = child.AddComponent<GhostObject>();
                CreateInspector();

                var errors = FindAuthoringErrors();
                Assert.That(errors.Count, Is.EqualTo(2), "Not being on the root and not being a prefab are separate problems, both must be shown.");
                Assert.That(errors[0].text, Does.Contain("root"));
                Assert.That(errors[1].text, Does.Contain("recognized prefab"));
                Assert.That(m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_GeneralSectionName).enabledInHierarchy, Is.False);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void ChildOfPrefabAsset_ShowsOnlyRootError()
        {
            var root = new GameObject("GhostObjectEditorTestNested");
            var child = new GameObject("Child");
            child.transform.SetParent(root.transform);
            child.AddComponent<GhostObject>();
            var prefab = SubSceneHelper.CreatePrefab(NetCodeTestWorld.k_GeneratedFolderBasePath, root);
            Object.DestroyImmediate(root);
            m_Ghost = prefab.transform.GetChild(0).GetComponent<GhostObject>();
            CreateInspector();

            var errors = FindAuthoringErrors();
            Assert.That(errors.Count, Is.EqualTo(1));
            Assert.That(errors[0].text, Does.Contain("must be on the root"));
        }

        [Test]
        public void PrefabRoot_ShowsNoAuthoringError()
        {
            CreateInspector();

            Assert.That(FindAuthoringErrors(), Is.Empty);
            Assert.That(m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_GeneralSectionName).enabledInHierarchy, Is.True);
        }

        [Test]
        public void SceneInstance_IsNotEditable()
        {
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(m_Ghost.gameObject);
            try
            {
                m_Ghost = instance.GetComponent<GhostObject>();
                CreateInspector();

                var general = m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_GeneralSectionName);
                Assert.That(general.enabledInHierarchy, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(instance);
            }
        }

        static IEnumerable<TestCaseData> PropertyFieldSections()
        {
            yield return new TestCaseData(nameof(BaseGhostSettings.HasOwner), GhostObjectInspector.k_GeneralSectionName);
            yield return new TestCaseData(BackingField(nameof(GhostObject.ParentReplication)), GhostObjectInspector.k_GeneralSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.RollbackPredictedSpawnedGhostState), GhostObjectInspector.k_PredictionSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.RollbackPredictionOnStructuralChanges), GhostObjectInspector.k_PredictionSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.TrackInterpolationDelay), GhostObjectInspector.k_PredictionSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.OptimizationMode), GhostObjectInspector.k_OptimizationSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.UsePreSerialization), GhostObjectInspector.k_OptimizationSectionName);
            yield return new TestCaseData(nameof(GhostObject.UseUniformScale), GhostObjectInspector.k_OptimizationSectionName);
            yield return new TestCaseData(BackingField(nameof(GhostObject.DelaySpawning)), GhostObjectInspector.k_AdvancedSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.GhostGroup), GhostObjectInspector.k_AdvancedSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.SupportAutoCommandTarget), GhostObjectInspector.k_AdvancedSectionName);
            yield return new TestCaseData(nameof(GhostObject.SkipAutomaticPrefabRegistration), GhostObjectInspector.k_AdvancedSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.SnapshotHistorySize), GhostObjectInspector.k_AdvancedSectionName);
            yield return new TestCaseData(nameof(BaseGhostSettings.FullTickSmoothing), GhostObjectInspector.k_AdvancedSectionName);
        }

        [TestCaseSource(nameof(PropertyFieldSections))]
        public void PropertyField_BindsExistingPropertyInExpectedSection(string propertyPath, string sectionName)
        {
            CreateInspector();

            Assert.That(m_Editor.serializedObject.FindProperty(propertyPath), Is.Not.Null, $"'{propertyPath}' is not a serialized property of GhostObject.");
            var field = FindPropertyField(propertyPath);
            Assert.That(field, Is.Not.Null, $"No field is bound to '{propertyPath}'.");
            Assert.That(field.GetFirstAncestorOfType<Foldout>()?.name, Is.EqualTo(sectionName));
        }

        [Test]
        public void LabelledFields_AreAligned()
        {
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_GeneralSectionName).value = true;
            Settle();

            var fields = m_InspectorRoot.Query(className: BaseField<int>.ussClassName).ToList();
            Assume.That(fields, Is.Not.Empty);
            foreach (var field in fields)
            {
                var label = field.Children().OfType<Label>().FirstOrDefault(l => l.ClassListContains(BaseField<int>.labelUssClassName));
                if (label == null || string.IsNullOrEmpty(label.text))
                    continue;
                Assert.That(field.ClassListContains(BaseField<int>.alignedFieldUssClassName), Is.True,
                    $"'{label.text}' is not aligned, so its label width won't follow the inspector width like the other fields.");
            }
        }

        [TestCase(GhostObjectInspector.k_ImportanceDropdownName, GhostObjectInspector.k_ScoreSliderName)]
        [TestCase(GhostObjectInspector.k_SendRateDropdownName, GhostObjectInspector.k_FrequencySliderName)]
        public void ExpandableField_ClickingLabelTogglesDetails(string dropdownName, string sliderName)
        {
            CreateInspector();
            var dropdown = m_InspectorRoot.Q<DropdownField>(dropdownName);
            var label = dropdown.labelElement;
            var details = m_InspectorRoot.Q(sliderName);
            // View data persists the expanded state across runs of this fixture window.
            dropdown.GetFirstAncestorOfType<ExpandableField>().value = false;
            Settle();
            Assert.That(IsVisible(details), Is.False);

            simulate.Click(label);
            Settle();
            Assert.That(IsVisible(details), Is.True);

            simulate.Click(label);
            Settle();
            Assert.That(IsVisible(details), Is.False);
        }

        [TestCase(GhostObjectInspector.k_ImportanceDropdownName)]
        [TestCase(GhostObjectInspector.k_SendRateDropdownName)]
        public void ExpandableField_PersistsExpandedState(string dropdownName)
        {
            CreateInspector();

            var expandable = m_InspectorRoot.Q<DropdownField>(dropdownName).GetFirstAncestorOfType<ExpandableField>();
            Assert.That(expandable.viewDataKey, Is.Not.Empty, "Editing a prefab asset rebuilds the inspector, so the expanded state must persist through view data.");
        }

        [TestCase("<DelaySpawning>k__BackingField", "Delayed Spawn")]
        [TestCase(nameof(GhostObject.UseUniformScale), "Uniform Scale")]
        public void PropertyField_UsesDesignLabel(string propertyPath, string expectedLabel)
        {
            CreateInspector();

            Assert.That(FindPropertyField(propertyPath).label, Is.EqualTo(expectedLabel));
        }

        [Test]
        public void ScoreSlider_WritesImportance()
        {
            CreateInspector();
            var slider = m_InspectorRoot.Q<Slider>(GhostObjectInspector.k_ScoreSliderName);

            slider.value = GhostObjectInspectorPresets.ScoreValueToPosition(25);
            Settle();

            Assert.That(m_Ghost.Importance, Is.EqualTo(25));
        }

        [Test]
        public void ScoreInput_WritesImportanceAndMovesSlider()
        {
            CreateInspector();
            var slider = m_InspectorRoot.Q<Slider>(GhostObjectInspector.k_ScoreSliderName);

            slider.Q<IntegerField>().value = 300;
            Settle();

            Assert.That(m_Ghost.Importance, Is.EqualTo(300));
            Assert.That(slider.value, Is.EqualTo(GhostObjectInspectorPresets.ScoreValueToPosition(300)).Within(1e-4f));
        }

        [TestCase(1, 0f)]
        [TestCase(4, 0.15f)]
        [TestCase(40, 0.4f)]
        [TestCase(250, 0.6f)]
        [TestCase(1000, 0.75f)]
        [TestCase(10000, 0.888f)]
        [TestCase(GhostObjectInspectorPresets.k_ScoreSliderMax, 1f)]
        public void ScoreSlider_IsLogarithmic(int importance, float expectedPosition)
        {
            m_Ghost.Importance = importance;
            CreateInspector();

            var slider = m_InspectorRoot.Q<Slider>(GhostObjectInspector.k_ScoreSliderName);
            Assert.That((slider.value - slider.lowValue) / (slider.highValue - slider.lowValue), Is.EqualTo(expectedPosition).Within(0.005f));
        }

        [TestCase(1)]
        [TestCase(7)]
        [TestCase(999)]
        [TestCase(1000)]
        [TestCase(1001)]
        [TestCase(42000)]
        [TestCase(GhostObjectInspectorPresets.k_MaxImportance)]
        [TestCase(GhostObjectInspectorPresets.k_ScoreSliderMax)]
        public void ScoreSlider_MappingRoundTrips(int importance)
        {
            Assert.That(GhostObjectInspectorPresets.ScorePositionToValue(GhostObjectInspectorPresets.ScoreValueToPosition(importance)), Is.EqualTo(importance).Within(importance / 1000 + 1));
        }

        [Test]
        public void ScoreSlider_NeverWritesAboveMaxImportance()
        {
            Assert.That(GhostObjectInspectorPresets.ScorePositionToValue(1f), Is.EqualTo(GhostObjectInspectorPresets.k_MaxImportance));
            Assert.That(GhostObjectInspectorPresets.ScorePositionToValue(2f), Is.EqualTo(GhostObjectInspectorPresets.k_MaxImportance), "Positions past the end of the track must not exceed what the runtime can store.");
        }

        [Test]
        public void ScoreInput_ClampsToMaxImportance()
        {
            CreateInspector();
            var slider = m_InspectorRoot.Q<Slider>(GhostObjectInspector.k_ScoreSliderName);

            slider.Q<IntegerField>().value = 100000;
            Settle();

            Assert.That(m_Ghost.Importance, Is.EqualTo(GhostObjectInspectorPresets.k_MaxImportance));
        }

        [Test]
        public void ImportancePreset_IsCappedAtMaxImportance()
        {
            var preset = GhostObjectInspectorPresets.GetImportancePreset(new Hybrid.EditorImportanceSuggestion { MinValue = 2000, MaxValue = 100000, Name = "Critical" });

            Assert.That(preset, Is.EqualTo(GhostObjectInspectorPresets.k_MaxImportance));
        }

        [Test]
        public void ScoreSlider_GrowsRangeForImportanceAboveMax()
        {
            const int importance = GhostObjectInspectorPresets.k_ScoreSliderMax * 2;
            m_Ghost.Importance = importance;
            CreateInspector();

            var slider = m_InspectorRoot.Q<Slider>(GhostObjectInspector.k_ScoreSliderName);
            Assert.That(slider.highValue, Is.GreaterThan(1f));
            Assert.That(slider.value, Is.EqualTo(slider.highValue));
            Assert.That(m_Ghost.Importance, Is.EqualTo(importance), "Showing the inspector must not clamp the stored value.");
        }

        [Test]
        public void FrequencySlider_WritesMaxSendRate()
        {
            CreateInspector();
            var slider = m_InspectorRoot.Q<SliderInt>(GhostObjectInspector.k_FrequencySliderName);

            slider.value = 10;
            Settle();

            Assert.That(m_Ghost.MaxSendRate, Is.EqualTo(10));
        }

        [Test]
        public void FrequencySlider_RightEndMeansEverySnapshot()
        {
            m_Ghost.MaxSendRate = 10;
            CreateInspector();
            var slider = m_InspectorRoot.Q<SliderInt>(GhostObjectInspector.k_FrequencySliderName);

            slider.value = slider.highValue;
            Settle();

            Assert.That(m_Ghost.MaxSendRate, Is.EqualTo(0), "The right end stores 0, so the ghost keeps sending every snapshot if the tick rate changes.");
        }

        [Test]
        public void FrequencySlider_EverySnapshotSitsAtRightEnd()
        {
            m_Ghost.MaxSendRate = 0;
            CreateInspector();

            var slider = m_InspectorRoot.Q<SliderInt>(GhostObjectInspector.k_FrequencySliderName);
            Assert.That(slider.lowValue, Is.EqualTo(1));
            Assert.That(slider.value, Is.EqualTo(slider.highValue));
            Assert.That(slider.Q<IntegerField>().value, Is.EqualTo(slider.highValue), "The number field shows the tick rate instead of 0.");
        }

        [TestCase(5, 5)]
        [TestCase(200, 0)]
        [TestCase(-3, 1)]
        public void FrequencyInput_MapsToSendRate(int typed, int expectedSendRate)
        {
            UseTempGlobalConfig(NetcodeConfig.HostWorldMode.BinaryWorlds, NetcodeConfig.PartialTickMode.PartialTicks);
            CreateInspector();

            m_InspectorRoot.Q<SliderInt>(GhostObjectInspector.k_FrequencySliderName).Q<IntegerField>().value = typed;
            Settle();

            Assert.That(m_Ghost.MaxSendRate, Is.EqualTo(expectedSendRate));
        }

        [Test]
        public void FrequencySlider_RangeFollowsTickRate()
        {
            var config = UseTempGlobalConfig(NetcodeConfig.HostWorldMode.BinaryWorlds, NetcodeConfig.PartialTickMode.PartialTicks);
            config.ClientServerTickRate = new ClientServerTickRate { SimulationTickRate = 120, NetworkTickRate = 120 };
            m_Ghost.MaxSendRate = 60;
            CreateInspector();

            var slider = m_InspectorRoot.Q<SliderInt>(GhostObjectInspector.k_FrequencySliderName);
            Assert.That(slider.highValue, Is.EqualTo(120));
            Assert.That(slider.value, Is.EqualTo(60), "60 Hz is every other snapshot at a 120 Hz tick rate, not the right end.");
        }

        [Test]
        public void GhostGroup_DisablesOptimizationModeAndShowsInfo()
        {
            CreateInspector();
            var optimizationMode = FindPropertyField(nameof(BaseGhostSettings.OptimizationMode));
            var info = m_InspectorRoot.Q<HelpBox>(GhostObjectInspector.k_GhostGroupInfoName);
            Assert.That(optimizationMode.enabledSelf, Is.True);
            Assert.That(IsDisplayed(info), Is.False);

            ModifyGhost(g => g.GhostGroup = true);

            Assert.That(optimizationMode.enabledSelf, Is.False);
            Assert.That(IsDisplayed(info), Is.True);
        }

        [Test]
        public void StaticOptimization_ShowsInfo()
        {
            CreateInspector();
            var info = m_InspectorRoot.Q<HelpBox>(GhostObjectInspector.k_StaticOptimizationInfoName);
            Assert.That(IsDisplayed(info), Is.False);

            ModifyGhost(g => g.OptimizationMode = GhostOptimizationMode.Static);

            Assert.That(IsDisplayed(info), Is.True);
        }

        [TestCase(nameof(BaseGhostSettings.SupportAutoCommandTarget))]
        [TestCase(nameof(BaseGhostSettings.TrackInterpolationDelay))]
        public void HasOwner_EnablesOwnerOnlySettings(string propertyPath)
        {
            CreateInspector();
            var field = FindPropertyField(propertyPath);
            Assert.That(field.enabledSelf, Is.False);
            Assert.That(GetHoverTooltip(field.Q<Label>()), Is.EqualTo(DescriptionAndReason(m_Editor.serializedObject.FindProperty(propertyPath).tooltip, GhostObjectInspector.k_NeedsHasOwnerReason)));

            ModifyGhost(g => g.HasOwner = true);

            Assert.That(field.enabledSelf, Is.True);
            Assert.That(GetHoverTooltip(field.Q<Label>()), Is.EqualTo(m_Editor.serializedObject.FindProperty(propertyPath).tooltip));
        }

        [TestCase(GhostModeMask.All, GhostMode.Interpolated, ExpectedResult = true)]
        [TestCase(GhostModeMask.All, GhostMode.Predicted, ExpectedResult = true)]
        [TestCase(GhostModeMask.All, GhostMode.OwnerPredicted, ExpectedResult = false)]
        [TestCase(GhostModeMask.Predicted, GhostMode.Interpolated, ExpectedResult = false)]
        [TestCase(GhostModeMask.Interpolated, GhostMode.Interpolated, ExpectedResult = true)]
        public bool StartAs_ShownOnlyForOnDemand(GhostModeMask supportedGhostModes, GhostMode defaultGhostMode)
        {
            m_Ghost.SupportedGhostModes = supportedGhostModes;
            m_Ghost.DefaultGhostMode = defaultGhostMode;
            m_Ghost.HasOwner = true;
            CreateInspector();
            var startAs = m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_StartAsDropdownName);
            Assert.That(startAs.enabledSelf, Is.EqualTo(supportedGhostModes != GhostModeMask.Interpolated));
            return IsDisplayed(startAs);
        }

        [Test]
        public void StartAs_OffersOnlyInterpolatedAndPredicted()
        {
            CreateInspector();
            var dropdown = m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_StartAsDropdownName);
            Assert.That(dropdown.choices, Is.EqualTo(new[] { nameof(GhostMode.Interpolated), nameof(GhostMode.Predicted) }));
        }

        [TestCase(1, ExpectedResult = GhostMode.Predicted)]
        [TestCase(0, ExpectedResult = GhostMode.Interpolated)]
        public GhostMode StartAs_Dropdown_WritesDefaultGhostMode(int index)
        {
            m_Ghost.DefaultGhostMode = index == 0 ? GhostMode.Predicted : GhostMode.Interpolated;
            CreateInspector();

            m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_StartAsDropdownName).index = index;
            Settle();

            Assert.That(m_Ghost.SupportedGhostModes, Is.EqualTo(GhostModeMask.All));
            return m_Ghost.DefaultGhostMode;
        }

        [TestCase(GhostMode.Interpolated, ExpectedResult = nameof(GhostMode.Interpolated))]
        [TestCase(GhostMode.Predicted, ExpectedResult = nameof(GhostMode.Predicted))]
        public string StartAs_ShowsDefaultGhostMode(GhostMode defaultGhostMode)
        {
            m_Ghost.DefaultGhostMode = defaultGhostMode;
            CreateInspector();
            return m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_StartAsDropdownName).value;
        }

        [Test]
        public void RollbackSettings_DisabledWhenPredictionIsOff()
        {
            CreateInspector();
            var rollbackLabel = m_InspectorRoot.Q<Label>(GhostObjectInspector.k_RollbackPredictionLabelName);
            var rollbackOnSpawn = FindPropertyField(nameof(BaseGhostSettings.RollbackPredictedSpawnedGhostState));
            var rollbackOnStructuralChanges = FindPropertyField(nameof(BaseGhostSettings.RollbackPredictionOnStructuralChanges));
            Assert.That(rollbackLabel.enabledSelf, Is.True);
            Assert.That(rollbackOnSpawn.enabledSelf, Is.True);
            Assert.That(rollbackOnStructuralChanges.enabledSelf, Is.True);

            ModifyGhost(g => g.SupportedGhostModes = GhostModeMask.Interpolated);

            Assert.That(rollbackLabel.enabledSelf, Is.False);
            Assert.That(rollbackOnSpawn.enabledSelf, Is.False);
            Assert.That(rollbackOnStructuralChanges.enabledSelf, Is.False);
            Assert.That(IsDisplayed(rollbackOnSpawn), Is.True);
        }

        [TestCase(GhostModeMask.Interpolated, ExpectedResult = false)]
        [TestCase(GhostModeMask.Predicted, ExpectedResult = true)]
        [TestCase(GhostModeMask.All, ExpectedResult = true)]
        public bool EnablePrediction_ShowsWhetherGhostCanBePredicted(GhostModeMask supportedGhostModes)
        {
            m_Ghost.SupportedGhostModes = supportedGhostModes;
            CreateInspector();
            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_EnablePredictionToggleName);
            Assert.That(m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName).enabledSelf, Is.EqualTo(toggle.value));
            Assert.That(GetHoverTooltip(toggle.Q<Label>()), Is.EqualTo(GhostObjectInspector.k_EnablePredictionTooltip));
            return toggle.value;
        }

        [TestCase(false, ExpectedResult = GhostModeMask.Interpolated)]
        [TestCase(true, ExpectedResult = GhostModeMask.All)]
        public GhostModeMask EnablePrediction_Toggle_WritesSupportedModesAndKeepsDefaultMode(bool enabled)
        {
            m_Ghost.SupportedGhostModes = enabled ? GhostModeMask.Interpolated : GhostModeMask.All;
            m_Ghost.DefaultGhostMode = GhostMode.Predicted;
            CreateInspector();

            m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_EnablePredictionToggleName).value = enabled;
            Settle();

            Assert.That(m_Ghost.DefaultGhostMode, Is.EqualTo(GhostMode.Predicted));
            return m_Ghost.SupportedGhostModes;
        }

        [TestCase(GhostModeMask.Interpolated, GhostMode.Interpolated, ExpectedResult = GhostObjectInspector.PredictionOption.OnDemand)]
        [TestCase(GhostModeMask.Predicted, GhostMode.Interpolated, ExpectedResult = GhostObjectInspector.PredictionOption.Always)]
        [TestCase(GhostModeMask.All, GhostMode.Interpolated, ExpectedResult = GhostObjectInspector.PredictionOption.OnDemand)]
        [TestCase(GhostModeMask.All, GhostMode.Predicted, ExpectedResult = GhostObjectInspector.PredictionOption.OnDemand)]
        [TestCase(GhostModeMask.All, GhostMode.OwnerPredicted, ExpectedResult = GhostObjectInspector.PredictionOption.OnlyOnOwner)]
        public GhostObjectInspector.PredictionOption PredictionOption_ShowsGhostModes(GhostModeMask supportedGhostModes, GhostMode defaultGhostMode)
        {
            m_Ghost.SupportedGhostModes = supportedGhostModes;
            m_Ghost.DefaultGhostMode = defaultGhostMode;
            m_Ghost.HasOwner = true;
            CreateInspector();

            var state = m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName).value;
            var selected = state.GetActiveOptions(stackalloc int[state.length]);
            Assert.That(selected.Length, Is.EqualTo(1));
            return (GhostObjectInspector.PredictionOption)selected[0];
        }

        [TestCase(GhostObjectInspector.PredictionOption.Always, GhostModeMask.Predicted, GhostMode.Interpolated)]
        [TestCase(GhostObjectInspector.PredictionOption.OnlyOnOwner, GhostModeMask.All, GhostMode.OwnerPredicted)]
        public void PredictionOption_Click_WritesGhostModes(GhostObjectInspector.PredictionOption option, GhostModeMask expectedSupportedGhostModes, GhostMode expectedDefaultGhostMode)
        {
            m_Ghost.SupportedGhostModes = GhostModeMask.All;
            m_Ghost.DefaultGhostMode = GhostMode.Interpolated;
            m_Ghost.HasOwner = true;
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            Settle();

            simulate.Click(m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName).GetButton((int)option));
            Settle();

            Assert.That(m_Ghost.SupportedGhostModes, Is.EqualTo(expectedSupportedGhostModes));
            Assert.That(m_Ghost.DefaultGhostMode, Is.EqualTo(expectedDefaultGhostMode));
        }

        [TestCase(GhostModeMask.Predicted, GhostMode.Predicted, ExpectedResult = GhostMode.Predicted)]
        [TestCase(GhostModeMask.All, GhostMode.OwnerPredicted, ExpectedResult = GhostMode.Interpolated)]
        public GhostMode PredictionOption_OnDemand_AllowsSwitching(GhostModeMask supportedGhostModes, GhostMode defaultGhostMode)
        {
            m_Ghost.SupportedGhostModes = supportedGhostModes;
            m_Ghost.DefaultGhostMode = defaultGhostMode;
            m_Ghost.HasOwner = true;
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            Settle();

            simulate.Click(m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName).GetButton((int)GhostObjectInspector.PredictionOption.OnDemand));
            Settle();

            Assert.That(m_Ghost.SupportedGhostModes, Is.EqualTo(GhostModeMask.All));
            return m_Ghost.DefaultGhostMode;
        }

        [Test]
        public void PredictionOption_Always_ResetsOwnerPredicted()
        {
            m_Ghost.SupportedGhostModes = GhostModeMask.All;
            m_Ghost.DefaultGhostMode = GhostMode.OwnerPredicted;
            m_Ghost.HasOwner = true;
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            Settle();

            simulate.Click(m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName).GetButton((int)GhostObjectInspector.PredictionOption.Always));
            Settle();

            Assert.That(m_Ghost.SupportedGhostModes, Is.EqualTo(GhostModeMask.Predicted));
            Assert.That(m_Ghost.DefaultGhostMode, Is.EqualTo(GhostMode.Interpolated));
        }

        [Test]
        public void EnablePrediction_OffAndOnFromAlways_LandsOnOnDemand()
        {
            m_Ghost.SupportedGhostModes = GhostModeMask.All;
            m_Ghost.DefaultGhostMode = GhostMode.OwnerPredicted;
            m_Ghost.HasOwner = true;
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            Settle();
            var group = m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName);
            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_EnablePredictionToggleName);

            simulate.Click(group.GetButton((int)GhostObjectInspector.PredictionOption.Always));
            Settle();
            toggle.value = false;
            Settle();
            toggle.value = true;
            Settle();

            Assert.That(group.value[(int)GhostObjectInspector.PredictionOption.OnDemand], Is.True);
            Assert.That(m_Ghost.SupportedGhostModes, Is.EqualTo(GhostModeMask.All));
            Assert.That(m_Ghost.DefaultGhostMode, Is.EqualTo(GhostMode.Interpolated));
        }

        [Test]
        public void PredictionOption_ClickSelectedOption_KeepsItSelected()
        {
            m_Ghost.SupportedGhostModes = GhostModeMask.Predicted;
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            Settle();
            var group = m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName);

            simulate.Click(group.GetButton((int)GhostObjectInspector.PredictionOption.Always));
            Settle();

            Assert.That(group.value[(int)GhostObjectInspector.PredictionOption.Always], Is.True);
            Assert.That(m_Ghost.SupportedGhostModes, Is.EqualTo(GhostModeMask.Predicted));
        }

        [Test]
        public void OnlyOnOwner_DisabledWithoutHasOwner()
        {
            CreateInspector();
            var group = m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName);
            var onlyOnOwner = group.GetButton((int)GhostObjectInspector.PredictionOption.OnlyOnOwner);
            Assert.That(onlyOnOwner.enabledSelf, Is.False);
            Assert.That(group.GetButton((int)GhostObjectInspector.PredictionOption.Always).enabledSelf, Is.True);
            Assert.That(GetHoverTooltip(onlyOnOwner), Is.EqualTo(DescriptionAndReason(onlyOnOwner.tooltip, GhostObjectInspector.k_NeedsHasOwnerReason)));

            ModifyGhost(g => g.HasOwner = true);

            Assert.That(onlyOnOwner.enabledSelf, Is.True);
            Assert.That(GetHoverTooltip(onlyOnOwner), Is.EqualTo(onlyOnOwner.tooltip).And.Not.Empty);
        }

        [TestCase(GhostModeMask.Predicted, GhostMode.Predicted, ExpectedResult = false)]
        [TestCase(GhostModeMask.All, GhostMode.OwnerPredicted, ExpectedResult = true)]
        public bool PredictionOption_MultiEdit_MixedOnlyWhenOptionsDiffer(GhostModeMask otherSupportedGhostModes, GhostMode otherDefaultGhostMode)
        {
            m_Ghost.SupportedGhostModes = GhostModeMask.Predicted;
            m_Ghost.DefaultGhostMode = GhostMode.Interpolated;
            m_Ghost.HasOwner = true;
            var other = CreateGhostPrefab("GhostObjectEditorTestOther");
            other.SupportedGhostModes = otherSupportedGhostModes;
            other.DefaultGhostMode = otherDefaultGhostMode;
            other.HasOwner = true;
            CreateInspector(m_Ghost, other);

            var group = m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName);
            if (!group.showMixedValue)
                Assert.That(group.value[(int)GhostObjectInspector.PredictionOption.Always], Is.True);
            return group.showMixedValue;
        }

        [TestCase(GhostModeMask.Predicted, GhostModeMask.All, ExpectedResult = false)]
        [TestCase(GhostModeMask.Interpolated, GhostModeMask.All, ExpectedResult = true)]
        public bool EnablePrediction_MultiEdit_MixedOnlyWhenPredictionDiffers(GhostModeMask firstSupportedGhostModes, GhostModeMask otherSupportedGhostModes)
        {
            m_Ghost.SupportedGhostModes = firstSupportedGhostModes;
            var other = CreateGhostPrefab("GhostObjectEditorTestOther");
            other.SupportedGhostModes = otherSupportedGhostModes;
            CreateInspector(m_Ghost, other);

            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_EnablePredictionToggleName);
            if (!toggle.showMixedValue)
                Assert.That(toggle.value, Is.True);
            return toggle.showMixedValue;
        }

        [TestCase(GhostMode.Interpolated, GhostMode.OwnerPredicted, ExpectedResult = new[] { GhostMode.Interpolated, GhostMode.Interpolated })]
        [TestCase(GhostMode.OwnerPredicted, GhostMode.Predicted, ExpectedResult = new[] { GhostMode.Interpolated, GhostMode.Predicted })]
        public GhostMode[] PredictionOption_MultiEdit_OnDemand_ResetsOwnerPredictedPerGhost(GhostMode firstDefaultGhostMode, GhostMode otherDefaultGhostMode)
        {
            m_Ghost.SupportedGhostModes = GhostModeMask.Predicted;
            m_Ghost.DefaultGhostMode = firstDefaultGhostMode;
            m_Ghost.HasOwner = true;
            var other = CreateGhostPrefab("GhostObjectEditorTestOther");
            other.SupportedGhostModes = GhostModeMask.Predicted;
            other.DefaultGhostMode = otherDefaultGhostMode;
            other.HasOwner = true;
            CreateInspector(m_Ghost, other);
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            Settle();

            simulate.Click(m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName).GetButton((int)GhostObjectInspector.PredictionOption.OnDemand));
            Settle();

            Assert.That(m_Ghost.SupportedGhostModes, Is.EqualTo(GhostModeMask.All));
            Assert.That(other.SupportedGhostModes, Is.EqualTo(GhostModeMask.All));
            return new[] { m_Ghost.DefaultGhostMode, other.DefaultGhostMode };
        }

        [Test]
        public void HoverTooltip_CutOffLabel_StartsWithFullName()
        {
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            m_InspectorRoot.style.width = 160;
            Settle();
            var field = FindPropertyField(nameof(BaseGhostSettings.TrackInterpolationDelay));
            var label = field.Q<Label>(className: BaseField<bool>.labelUssClassName);
            Assume.That(label.isElided, Is.True, "The label must be cut off for this test.");

            var description = m_Editor.serializedObject.FindProperty(nameof(BaseGhostSettings.TrackInterpolationDelay)).tooltip;
            Assert.That(GetHoverTooltip(label), Is.EqualTo(label.text + "\n" + DescriptionAndReason(description, GhostObjectInspector.k_NeedsHasOwnerReason)));

            ModifyGhost(g => g.HasOwner = true);

            Assert.That(GetHoverTooltip(label), Is.EqualTo(label.text + "\n" + description));
        }

        [Test]
        public void HoverTooltip_CutOffPredictionButton_StartsWithFullName()
        {
            CreateInspector();
            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            m_InspectorRoot.style.width = 220;
            Settle();
            var button = m_InspectorRoot.Q<ToggleButtonGroup>(GhostObjectInspector.k_PredictionOptionGroupName).GetButton((int)GhostObjectInspector.PredictionOption.OnDemand);
            var description = button.tooltip;
            Assume.That(button.isElided, Is.True, "The button text must be cut off for this test.");

            Assert.That(button.tooltip, Is.EqualTo(description));
            Assert.That(GetHoverTooltip(button), Is.EqualTo(button.text + "\n" + description));
        }

        [Test]
        public void OwnerPredictedWithoutOwner_EnableHasOwnerResolvesError()
        {
            m_Ghost.SupportedGhostModes = GhostModeMask.All;
            m_Ghost.DefaultGhostMode = GhostMode.OwnerPredicted;
            m_Ghost.HasOwner = false;
            CreateInspector();
            var error = m_InspectorRoot.Q(GhostObjectInspector.k_OwnerPredictedErrorName);
            Assert.That(IsDisplayed(error), Is.True);
            var buttons = error.Query<Button>().ToList();
            Assert.That(buttons, Has.Count.EqualTo(1));

            m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_PredictionSectionName).value = true;
            Settle();
            simulate.Click(buttons[0]);
            Settle();

            Assert.That(IsDisplayed(error), Is.False);
            Assert.That(m_Ghost.HasOwner, Is.True);
            Assert.That(m_Ghost.DefaultGhostMode, Is.EqualTo(GhostMode.OwnerPredicted));
        }

        [Test]
        public void OwnerPredictedError_SitsDirectlyBelowPredict()
        {
            CreateInspector();
            var option = m_InspectorRoot.Q(GhostObjectInspector.k_PredictionOptionGroupName);
            var error = m_InspectorRoot.Q(GhostObjectInspector.k_OwnerPredictedErrorName);
            Assert.That(error.hierarchy.parent, Is.SameAs(option.hierarchy.parent));
            Assert.That(error.hierarchy.parent.IndexOf(error), Is.EqualTo(option.hierarchy.parent.IndexOf(option) + 1));
        }

        [Test]
        public void FullTickSmoothing_DisabledWhenItHasNoEffect()
        {
            var config = UseTempGlobalConfig(NetcodeConfig.HostWorldMode.BinaryWorlds, NetcodeConfig.PartialTickMode.PartialTicks);
            CreateInspector();
            var field = FindPropertyField(nameof(BaseGhostSettings.FullTickSmoothing));
            var label = field.Q<Label>();
            var reason = GhostObjectEditor.GetFullTickSmoothingDisabledReason(m_Ghost, config);

            Assert.That(reason, Is.Not.Null);
            Assert.That(field.enabledSelf, Is.False);
            Assert.That(GetHoverTooltip(label), Is.EqualTo(DescriptionAndReason(m_Editor.serializedObject.FindProperty(nameof(BaseGhostSettings.FullTickSmoothing)).tooltip, reason)), "Hovering the field must explain why it's disabled.");

            var serializedConfig = new SerializedObject(config);
            serializedConfig.FindProperty(nameof(NetcodeConfig.PartialTickModeSelection)).intValue = (int)NetcodeConfig.PartialTickMode.FullTicksOnly;
            serializedConfig.ApplyModifiedProperties();
            Settle();

            Assert.That(field.enabledSelf, Is.True);
            Assert.That(GetHoverTooltip(field.Q<Label>()), Is.EqualTo(m_Editor.serializedObject.FindProperty(nameof(BaseGhostSettings.FullTickSmoothing)).tooltip));
        }

        static string DescriptionAndReason(string description, string reason) => string.IsNullOrEmpty(description) ? reason : description + "\n\n" + reason;

        static string GetHoverTooltip(VisualElement element)
        {
            using var evt = TooltipEvent.GetPooled();
            evt.target = element;
            element.SendEvent(evt);
            return evt.tooltip;
        }

        [Test]
        public void SendRateWarning_ShownWhenSentLessOftenThanInterpolationWindow()
        {
            m_Ghost.MaxSendRate = 1;
            CreateInspector();

            var config = Hybrid.NetcodeClientAndServerSettings.instance?.GlobalNetcodeConfig;
            Assume.That(GhostObjectEditor.GetSendRateWarning(m_Ghost, config), Is.Not.Null, "1Hz should be below any interpolation window.");
            var warning = m_InspectorRoot.Q<HelpBox>(GhostObjectInspector.k_SendRateWarningName);
            Assert.That(IsDisplayed(warning), Is.True);

            ModifyGhost(g => g.MaxSendRate = 0);

            Assert.That(IsDisplayed(warning), Is.False);
        }

        [Test]
        public void MultiEdit_AnyTargetNotEditable_DisablesContent()
        {
            var editable = new GameObject("GhostObjectEditorTestEditable").AddComponent<GhostObject>();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(m_Ghost.gameObject);
            try
            {
                CreateInspector(editable);
                Assume.That(m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_GeneralSectionName).enabledInHierarchy, Is.True);
                Object.DestroyImmediate(m_Editor);

                CreateInspector(editable, instance.GetComponent<GhostObject>());

                var general = m_InspectorRoot.Q<Foldout>(GhostObjectInspector.k_GeneralSectionName);
                Assert.That(general.enabledInHierarchy, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(editable.gameObject);
                Object.DestroyImmediate(instance);
            }
        }

        [Test]
        public void RigidbodyReplication_HiddenWithoutRigidbody()
        {
            CreateInspector();

            Assert.That(m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_RigidbodyReplicationToggleName), Is.Null);
        }

        [Test]
        public void RigidbodyReplication_OnByDefault_BelowParentReplication()
        {
            m_Ghost = CreateGhostPrefab("GhostObjectEditorTestRigidbody", withRigidbody: true);
            CreateInspector();

            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_RigidbodyReplicationToggleName);
            Assert.That(toggle, Is.Not.Null);
            Assert.That(toggle.value, Is.True);
            Assert.That(m_Ghost.GetComponent<GhostRigidbody>(), Is.Not.Null);
            Assert.That(toggle.ClassListContains(BaseField<bool>.alignedFieldUssClassName), Is.True);

            var parentReplication = FindPropertyField(BackingField(nameof(GhostObject.ParentReplication)));
            var general = parentReplication.parent;
            Assert.That(general.IndexOf(toggle), Is.EqualTo(general.IndexOf(parentReplication) + 1));
        }

        [Test]
        public void RigidbodyReplication_TogglesGhostRigidbodyOnAllTargets()
        {
            m_Ghost = CreateGhostPrefab("GhostObjectEditorTestRigidbody", withRigidbody: true);
            var other = CreateGhostPrefab("GhostObjectEditorTestRigidbodyOther", withRigidbody: true);
            CreateInspector(m_Ghost, other);
            var toggle = m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_RigidbodyReplicationToggleName);

            toggle.value = false;

            Assert.That(m_Ghost.GetComponent<GhostRigidbody>(), Is.Null);
            Assert.That(other.GetComponent<GhostRigidbody>(), Is.Null);

            Undo.PerformUndo();

            Assert.That(m_Ghost.GetComponent<GhostRigidbody>(), Is.Not.Null);
            Assert.That(other.GetComponent<GhostRigidbody>(), Is.Not.Null);
        }

        [Test]
        public void RigidbodyReplication_DifferentValues_ShowMixedValue()
        {
            m_Ghost = CreateGhostPrefab("GhostObjectEditorTestRigidbody", withRigidbody: true);
            var other = CreateGhostPrefab("GhostObjectEditorTestRigidbodyOther", withRigidbody: true);
            Object.DestroyImmediate(other.GetComponent<GhostRigidbody>(), true);
            other.HadRigidbody = true;
            CreateInspector(m_Ghost, other);

            Assert.That(m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_RigidbodyReplicationToggleName).showMixedValue, Is.True);
        }

        [Test]
        public void MultiEdit_PresetWritesAllTargets()
        {
            var other = CreateGhostPrefab("GhostObjectEditorTestOther");
            CreateInspector(m_Ghost, other);
            var dropdown = m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_ImportanceDropdownName);

            dropdown.index = dropdown.choices.FindIndex(c => c.StartsWith("Medium Importance"));
            Settle();

            Assert.That(m_Ghost.Importance, Is.EqualTo(40));
            Assert.That(other.Importance, Is.EqualTo(40));
        }

        [Test]
        public void MultiEdit_DifferentValues_ShowMixedValue()
        {
            var other = CreateGhostPrefab("GhostObjectEditorTestOther");
            m_Ghost.Importance = 1;
            other.Importance = 100;
            m_Ghost.MaxSendRate = 0;
            other.MaxSendRate = 10;
            m_Ghost.UseSingleBaseline = false;
            other.UseSingleBaseline = true;
            CreateInspector(m_Ghost, other);

            Assert.That(m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_ImportanceDropdownName).showMixedValue, Is.True);
            Assert.That(m_InspectorRoot.Q<DropdownField>(GhostObjectInspector.k_SendRateDropdownName).showMixedValue, Is.True);
            Assert.That(m_InspectorRoot.Q<Toggle>(GhostObjectInspector.k_UseSingleBaselineToggleName).showMixedValue, Is.True);
        }

        [Test]
        public void FullTickSmoothing_UpdatesLiveWhenNetcodeConfigChanges()
        {
            var config = UseTempGlobalConfig(NetcodeConfig.HostWorldMode.BinaryWorlds, NetcodeConfig.PartialTickMode.PartialTicks);
            CreateInspector();
            var field = FindPropertyField(nameof(BaseGhostSettings.FullTickSmoothing));
            Assert.That(field.enabledSelf, Is.False, "Partial ticks without a single world host make smoothing a no-op.");

            var serializedConfig = new SerializedObject(config);
            serializedConfig.FindProperty(nameof(NetcodeConfig.PartialTickModeSelection)).intValue = (int)NetcodeConfig.PartialTickMode.FullTicksOnly;
            serializedConfig.ApplyModifiedProperties();
            Settle();

            Assert.That(field.enabledSelf, Is.True);
        }

        [Test]
        public void FullTickSmoothing_UpdatesLiveWhenGlobalConfigIsSwapped()
        {
            UseTempGlobalConfig(NetcodeConfig.HostWorldMode.BinaryWorlds, NetcodeConfig.PartialTickMode.PartialTicks);
            CreateInspector();
            var field = FindPropertyField(nameof(BaseGhostSettings.FullTickSmoothing));
            Assert.That(field.enabledSelf, Is.False);

            UseTempGlobalConfig(NetcodeConfig.HostWorldMode.SingleWorld, NetcodeConfig.PartialTickMode.PartialTicks);
            simulate.FrameUpdateMs(1000);
            Settle();

            Assert.That(field.enabledSelf, Is.True, "Swapping the global NetcodeConfig must refresh the inspector.");
        }
    }
}
