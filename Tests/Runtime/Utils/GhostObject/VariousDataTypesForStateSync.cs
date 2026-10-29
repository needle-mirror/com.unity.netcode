using System;
using UnityEngine.Assertions;
using Unity.Entities;

namespace Unity.Netcode.Tests
{
    // [Serializable] on these test component types so GhostField<T>/GhostComponentRef<T>'s [SerializeField] m_Value
    // (the authored initial value) is serializable, satisfying the UAC1001 serialization analyzer.
    [Serializable]
    internal struct SimpleStruct : IComponentData
    {
        [GhostField] public int someField;
    }

    [Serializable]
    internal struct SimpleStructForInit : IComponentData
    {
        [GhostField] public int someField;
    }

    [Serializable]
    internal struct NonGhostStruct : IComponentData
    {
        public int nonGhostField;
    }

    [Serializable]
    internal struct EmptyStruct : IComponentData
    {

    }

    [Serializable]
    internal struct ComposedComponent : IComponentData
    {
        [Serializable]
        internal struct SomeChildStruct : IComponentData
        {
            [GhostField] public int intField;
        }

        public SomeChildStruct someChildStruct;
        [GhostField] public int someIntField;
    }

    [Serializable]
    internal struct NonComponentStruct
    {
        public int someField;
    }

    [Serializable] struct SomeComponent1 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent2 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent3 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent4 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent5 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent6 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent7 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent8 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent9 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent10 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent11 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent12 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent13 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent14 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent15 : IComponentData { [GhostField] public int someValue; }
    [Serializable] struct SomeComponent16 : IComponentData { [GhostField] public int someValue; }

    internal partial class VariousDataTypesForStateSync : GhostBehaviour
    {
        // test variables
        public GhostField<int> someInt;
        public GhostField<float> someFloat;
        public GhostField<long> someLong;

        // different accesses
        internal GhostField<int> someInternalField;
        private GhostField<int> m_SomePrivateField;
        public GhostField<int> SomeProperty => m_SomePrivateField; // test that this isn't included in source gen, since it's only a property

        // different structs
        public GhostField<NonComponentStruct> nonComponentStruct;
        public GhostField<SimpleStruct> simpleStruct;
        public GhostField<NonGhostStruct> nonGhostStruct;
        public GhostField<ComposedComponent> composedComponent;
        // public GhostField<GhostObject> ghostLink; // TODO-release

        // test bridges
        public GhostComponentRef<SimpleStruct> SimpleStructBridged;
        public GhostComponentRef<NonGhostStruct> NonGhostStructBridged;
        public GhostComponentRef<EmptyStruct> EmptyStructBridged;
        public GhostComponentRef<ComposedComponent> ComposedComponentBridged;

        // test initial value
        public GhostField<int> SomeValueInit = new(100);
        public GhostComponentRef<SimpleStructForInit> SimpleStructInit = new(new SimpleStructForInit() { someField = 100 });

        // test settings
        public GhostField<float> quantizedVariable = new(fieldConfig: new() { Quantization = 1 });

        // test many components on the same entity, above 15 (for the ComponentTypeSet limit)
        // Shouldn't use GhostField for this, since the goal eventually is to have some smart merging of generated components
        public GhostComponentRef<SomeComponent1> bridgeVar1;
        public GhostComponentRef<SomeComponent2> bridgeVar2;
        public GhostComponentRef<SomeComponent3> bridgeVar3;
        public GhostComponentRef<SomeComponent4> bridgeVar4;
        public GhostComponentRef<SomeComponent5> bridgeVar5;
        public GhostComponentRef<SomeComponent6> bridgeVar6;
        public GhostComponentRef<SomeComponent7> bridgeVar7;
        public GhostComponentRef<SomeComponent8> bridgeVar8;
        public GhostComponentRef<SomeComponent9> bridgeVar9;
        public GhostComponentRef<SomeComponent10> bridgeVar10;
        public GhostComponentRef<SomeComponent11> bridgeVar11;
        public GhostComponentRef<SomeComponent12> bridgeVar12;
        public GhostComponentRef<SomeComponent13> bridgeVar13;
        public GhostComponentRef<SomeComponent14> bridgeVar14;
        public GhostComponentRef<SomeComponent15> bridgeVar15;
        public GhostComponentRef<SomeComponent16> bridgeVar16;

        public void ValidateValues(int expected, float expectedQuantized, int nonReplicatedExpected)
        {
            Assert.AreEqual(expected, someInt.Value);
            Assert.AreEqual(expected, someFloat.Value);
            Assert.AreEqual(expected, someLong.Value);
            Assert.AreEqual(expected, someInternalField.Value);
            Assert.AreEqual(expected, m_SomePrivateField.Value);
            Assert.AreEqual(expected, SomeProperty.Value); // test that this isn't included in source gen, since it's only a property
            Assert.AreEqual(expected, nonComponentStruct.Value.someField);
            Assert.AreEqual(expected, simpleStruct.Value.someField);
            Assert.AreEqual(expected, nonGhostStruct.Value.nonGhostField);
            Assert.AreEqual(expected, composedComponent.Value.someIntField);
            Assert.AreEqual(expected, composedComponent.Value.someChildStruct.intField);
            Assert.AreEqual(expected, SimpleStructBridged.Read().someField);
            Assert.AreEqual(nonReplicatedExpected, NonGhostStructBridged.Read().nonGhostField);
            Assert.AreEqual(expected, ComposedComponentBridged.Read().someIntField);
            Assert.AreEqual(expected+100, SomeValueInit.Value);
            Assert.AreEqual(expected+100, SimpleStructInit.Read().someField);
            Assert.AreApproximatelyEqual(expectedQuantized, quantizedVariable.Value, 0.000_01f);
            Assert.IsTrue(this.Ghost.World.EntityManager.HasComponent<EmptyStruct>(this.Ghost.Entity), "check for the presence of the empty struct, should still have a component for it");

            Assert.AreEqual(expected, bridgeVar1.Read().someValue);
            Assert.AreEqual(expected, bridgeVar2.Read().someValue);
            Assert.AreEqual(expected, bridgeVar3.Read().someValue);
            Assert.AreEqual(expected, bridgeVar4.Read().someValue);
            Assert.AreEqual(expected, bridgeVar5.Read().someValue);
            Assert.AreEqual(expected, bridgeVar6.Read().someValue);
            Assert.AreEqual(expected, bridgeVar7.Read().someValue);
            Assert.AreEqual(expected, bridgeVar8.Read().someValue);
            Assert.AreEqual(expected, bridgeVar9.Read().someValue);
            Assert.AreEqual(expected, bridgeVar10.Read().someValue);
            Assert.AreEqual(expected, bridgeVar11.Read().someValue);
            Assert.AreEqual(expected, bridgeVar12.Read().someValue);
            Assert.AreEqual(expected, bridgeVar13.Read().someValue);
            Assert.AreEqual(expected, bridgeVar14.Read().someValue);
            Assert.AreEqual(expected, bridgeVar15.Read().someValue);
            Assert.AreEqual(expected, bridgeVar16.Read().someValue);
        }

        public void IncrementValues()
        {
            someInt.Value += 1;
            someFloat.Value += 1;
            someLong.Value += 1;
            someInternalField.Value += 1;
            var prop = SomeProperty;
            prop.Value += 1;

            var value = nonComponentStruct.Value;
            value.someField += 1;
            nonComponentStruct.Value = value;
            var simpleStructValue = simpleStruct.Value;
            simpleStructValue.someField += 1;
            simpleStruct.Value = simpleStructValue;
            var ghostStruct = nonGhostStruct.Value;
            ghostStruct.nonGhostField += 1;
            nonGhostStruct.Value = ghostStruct;
            var component = composedComponent.Value;
            component.someIntField += 1;
            composedComponent.Value = component;
            var valueSomeChildStruct = composedComponent.Value.someChildStruct;
            valueSomeChildStruct.intField += 1;
            var componentValue = composedComponent.Value;
            componentValue.someChildStruct = valueSomeChildStruct;
            composedComponent.Value = componentValue;

            var simpleStructBridgedValue = SimpleStructBridged.Read();
            simpleStructBridgedValue.someField += 1;
            SimpleStructBridged.Write(simpleStructBridgedValue);
            var nonGhostStructBridged = NonGhostStructBridged.Read();
            nonGhostStructBridged.nonGhostField += 1;
            NonGhostStructBridged.Write(nonGhostStructBridged);
            var composedValueBridged = ComposedComponentBridged.Read();
            composedValueBridged.someIntField += 1;
            ComposedComponentBridged.Write(composedValueBridged);
            var childStructBridged = ComposedComponentBridged.Read().someChildStruct;
            childStructBridged.intField += 1;
            var value1 = ComposedComponentBridged.Read();
            value1.someChildStruct = childStructBridged;
            ComposedComponentBridged.Write(value1);

            SomeValueInit.Value += 1;
            var structForInitCheck = SimpleStructInit.Read();
            structForInitCheck.someField += 1;
            SimpleStructInit.Write(structForInitCheck);

            quantizedVariable.Value += 0.1f;

            var component1 = bridgeVar1.Read();
            component1.someValue += 1;
            bridgeVar1.Write(component1);
            var component2 = bridgeVar2.Read();
            component2.someValue += 1;
            bridgeVar2.Write(component2);
            var component3 = bridgeVar3.Read();
            component3.someValue += 1;
            bridgeVar3.Write(component3);
            var component4 = bridgeVar4.Read();
            component4.someValue += 1;
            bridgeVar4.Write(component4);
            var component5 = bridgeVar5.Read();
            component5.someValue += 1;
            bridgeVar5.Write(component5);
            var component6 = bridgeVar6.Read();
            component6.someValue += 1;
            bridgeVar6.Write(component6);
            var component7 = bridgeVar7.Read();
            component7.someValue += 1;
            bridgeVar7.Write(component7);
            var component8 = bridgeVar8.Read();
            component8.someValue += 1;
            bridgeVar8.Write(component8);
            var component9 = bridgeVar9.Read();
            component9.someValue += 1;
            bridgeVar9.Write(component9);
            var component10 = bridgeVar10.Read();
            component10.someValue += 1;
            bridgeVar10.Write(component10);
            var component11 = bridgeVar11.Read();
            component11.someValue += 1;
            bridgeVar11.Write(component11);
            var component12 = bridgeVar12.Read();
            component12.someValue += 1;
            bridgeVar12.Write(component12);
            var component13 = bridgeVar13.Read();
            component13.someValue += 1;
            bridgeVar13.Write(component13);
            var component14 = bridgeVar14.Read();
            component14.someValue += 1;
            bridgeVar14.Write(component14);
            var component15 = bridgeVar15.Read();
            component15.someValue += 1;
            bridgeVar15.Write(component15);
            var component16 = bridgeVar16.Read();
            component16.someValue += 1;
            bridgeVar16.Write(component16);
        }
    }
}
