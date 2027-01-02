# XEngine Collections

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

The collection surface includes `NativeSlice<T>` for borrowed strided views and
`NativeReference<T>` with explicit allocator selection. Slice disposal only
invalidates the view and leaves the source container owned by its creator.

`NativeParallelHashMap<TKey,TValue>.AsReadOnly()` returns a non-owning read view
for jobs and systems that should not receive mutation methods. The view reflects
later map changes and never disposes the source map.
`NativeParallelMultiHashMap<TKey,TValue>.AsReadOnly()` provides the corresponding
read-only first/next value iteration contract for multi-value keys.

