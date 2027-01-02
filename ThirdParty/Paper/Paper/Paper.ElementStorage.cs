// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.PaperUI.LayoutEngine;

namespace XEngine.PaperUI;

/// <summary> Manages a tree of UI elements stored in a dense array, providing creation, destruction, lookup by ID, and integrity validation for debugging. </summary>
public partial class Paper
{
    private ElementData[] _elements = new ElementData[1024];
    private int _elementCount = 0;
    private Stack<int> _freeIndices = new Stack<int>();
    private int _rootElementIndex = -1;

    // O(1) id -> index lookup, kept in sync with CreateElement/DestroyElement/ClearElements.
    // Replaces the per-frame O(N) linear scan FindElementHandleByID used to do (it runs many
    // times per frame across the interaction/hover/focus/hit-test paths).
    private readonly Dictionary<int, int> _idToIndex = new Dictionary<int, int>();

    public int ElementCount => _elementCount;

    /// <summary> Returns a writable reference to the ElementData at the given index. The index must be between 0 (inclusive) and ElementCount (exclusive); otherwise throws IndexOutOfRangeException. </summary>
    public ref ElementData GetElementData(int index)
    {
        if (index < 0 || index >= _elementCount)
            throw new IndexOutOfRangeException($"Element index {index} is out of range");
        return ref _elements[index];
    }

    /// <summary> Creates a new element with the specified id and returns a handle to it. If the id already exists, the element is still created but the existing style mapping is preserved. </summary>
    public ElementHandle CreateElement(int id)
    {
        int index;
        List<int>? reuseKids;
        if (_freeIndices.Count > 0)
        {
            index = _freeIndices.Pop();
            reuseKids = _elements[index].ChildIndices;
        }
        else
        {
            if (_elementCount >= _elements.Length)
            {
                var newElements = new ElementData[_elements.Length * 2];
                Array.Copy(_elements, newElements, _elementCount);
                _elements = newElements;
            }
            index = _elementCount;
            reuseKids = index < _elements.Length ? _elements[index].ChildIndices : null;
            _elementCount++;
        }

        // Drain any stateful event bridges of the slot being reused (both free-list and
        // fresh-slot paths) before it is overwritten, so pooled bridges return to their pools.
        if (_elementCount > index)
        {
            var previous = _elements[index];
            ElementData.ReturnBridges(ref previous);
        }

        ElementData elementData = ElementData.Create(id, reuseKids);
        // Share the one persistent per-id style and reset it for this frame: current values revert
        // to defaults, and the builder's declarations below define the element (anything omitted
        // reverts). Persistent animation state survives the reset (it lives out-of-line).
        elementData._elementStyle = GetOrCreateStyle(id);
        elementData._elementStyle.BeginFrame();
        _elements[index] = elementData;

        // First writer wins, matching the old linear scan's "return first match" for duplicate ids.
        _idToIndex.TryAdd(id, index);
        return new ElementHandle(this, index);
    }

    /// <summary> Destroys the element identified by the handle, recursively destroys all its children, and reclaims its storage for reuse. If the handle is not valid the call is silently ignored. </summary>
    public void DestroyElement(ElementHandle handle)
    {
        if (!handle.IsValid)
            return;

        ref var elementData = ref handle.Data;

        // Remove from parent's children list
        if (elementData.ParentIndex != -1)
        {
            ref var parentData = ref GetElementData(elementData.ParentIndex);
            parentData.ChildIndices.Remove(handle.Index);
        }

        // Recursively destroy all children (DestroyElement removes the child from this list).
        while (elementData.ChildIndices.Count > 0)
        {
            int childIndex = elementData.ChildIndices[elementData.ChildIndices.Count - 1];
            DestroyElement(new ElementHandle(this, childIndex));
        }

        // Keep the child-index list on the free slot so the next CreateElement can reuse it.
        List<int> kids = elementData.ChildIndices;
        int destroyedId = elementData.ID;
        elementData = default;
        elementData.ChildIndices = kids;
        kids.Clear();
        if (_idToIndex.TryGetValue(destroyedId, out int mappedIdx) && mappedIdx == handle.Index)
            _idToIndex.Remove(destroyedId);
        _freeIndices.Push(handle.Index);
    }

    /// <summary> Returns the ElementHandle of the root element, or throws InvalidOperationException if the root element has not been initialized. </summary>
    public ElementHandle GetRootElementHandle()
    {
        if (_rootElementIndex == -1)
            throw new InvalidOperationException("Root element not initialized");
        return new ElementHandle(this, _rootElementIndex);
    }

    internal void InitializeRootElement(float width, float height)
    {
        var rootHandle = CreateElement(0);
        _rootElementIndex = rootHandle.Index;

        ref var rootData = ref rootHandle.Data;
        rootData._elementStyle.SetNextValue(GuiProp.Width, UnitValue.Pixels(width));
        rootData._elementStyle.SetNextValue(GuiProp.Height, UnitValue.Pixels(height));
    }

    internal void ClearElements()
    {
        _elementCount = 0;
        _freeIndices.Clear();
        _rootElementIndex = -1;
        _idToIndex.Clear();
    }

    /// <summary>
    /// Discard the previous frame between frames before unloading plugin code. Slots outside
    /// ElementCount can still own callbacks from a larger frame. Don't recycle those captures.
    /// Persistent styles, focus and per-ID widget state survive the next frame rebuild.
    /// </summary>
    public void DiscardFrameForReload()
    {
        ClearElements();
        Array.Clear(_elements, 0, _elements.Length);
        _elementStack.Clear();
        InitializeRootElement(_width, _height);
        _rootElementHandle = GetRootElementHandle();
        _elementStack.Push(_rootElementHandle);
        RequestFollowUpFrame();
    }

    /// <summary>Release captured values and plugin types from the shared pools of all surfaces.</summary>
    public static void ClearHandlerPoolsForReload()
    {
        StatefulPools<IClickStateful>.Clear();
        StatefulPools<IDragStateful>.Clear();
        StatefulPools<IScrollStateful>.Clear();
        StatefulPools<IElementStateful>.Clear();
        StatefulPools<IKeyStateful>.Clear();
        StatefulPools<ITextStateful>.Clear();
        StatefulPools<IFocusStateful>.Clear();
        StatefulPools<IPostLayoutStateful>.Clear();
    }

    // Helper method to find element by ID. O(1) via _idToIndex, with an ID re-check so a stale/reused
    // slot can never resolve to the wrong element.
    /// <summary> Returns an ElementHandle for the element with the given numeric ID, or an invalid handle if no element with that ID exists. </summary>
    public ElementHandle FindElementHandleByID(int id)
    {
        if (_idToIndex.TryGetValue(id, out int index) && index >= 0 && index < _elementCount && _elements[index].ID == id)
            return new ElementHandle(this, index);
        return default;
    }

    // Validation method for debugging
    /// <summary> Validates parent-child relationship consistency of all elements. Throws InvalidOperationException if any element has a dangling parent reference, a missing child link, or an out-of-range index. </summary>
    public void ValidateElementIntegrity()
    {
        for (int i = 0; i < _elementCount; i++)
        {
            if (_freeIndices.Contains(i))
                continue;

            ref var element = ref _elements[i];

            // Validate parent-child relationships
            if (element.ParentIndex != -1)
            {
                if (element.ParentIndex < 0 || element.ParentIndex >= _elementCount)
                    throw new InvalidOperationException($"Element {i} has invalid parent index {element.ParentIndex}");

                ref var parent = ref _elements[element.ParentIndex];
                if (!parent.ChildIndices.Contains(i))
                    throw new InvalidOperationException($"Element {i} claims parent {element.ParentIndex} but parent doesn't list it as child");
            }

            foreach (int childIndex in element.ChildIndices)
            {
                if (childIndex < 0 || childIndex >= _elementCount)
                    throw new InvalidOperationException($"Element {i} has invalid child index {childIndex}");

                ref var child = ref _elements[childIndex];
                if (child.ParentIndex != i)
                    throw new InvalidOperationException($"Element {i} claims child {childIndex} but child doesn't reference it as parent");
            }
        }
    }
}
