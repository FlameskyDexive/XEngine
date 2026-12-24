# IL Interpreter hot update

IL Interpreter is the official optional package `com.xengine.ilinterpreter`: it lets AOT players
execute **hot-update C# assemblies** without going through CLR loading — supported ECMA-335 IL
is interpreted as pure data. It solves a different need than [XTS](xts.md): the hot-updated code
is still C#, reusing your existing codebase and toolchain.

The package ships with the editor but is **not installed by default**: add
`"com.xengine.ilinterpreter"` to `Packages/manifest.json` or install it from Package Manager.
It supports the Windows desktop player and the HarmonyOS player.

## Working model

- The AOT player image pins the VM, the engine, host bridges, and the required generic
  instantiations; hot-update DLLs are **never loaded through the CLR**, so the AOT image needs
  no substitution whatsoever.
- The **Interpreted Assembly (IL VM)** switch on an assembly definition marks a `.asmdef` as an
  interpreted assembly: it compiles into a separate module directory, is excluded from CLR
  loading and auto-referencing, and is left out of the player's managed assembly closure.
- The dependency direction is fixed: **interpreted assemblies → interpreted assemblies / host
  contracts**. A normal (AOT host) assembly referencing an interpreted assembly fails the
  compile plan outright — the hot-update boundary surfaces at compile time, not at runtime.

## Compatibility contract

The interpreter has an explicit contract over IL shapes; unsupported constructs fail at
**module validation or build time** with locating information (module hash, method token, IL
offset) — **it never silently falls back to the CLR**.

| Shape | Status |
|---|---|
| Numeric ops, comparisons, conversions; checked overflow; divide-by-zero | Supported (covered by differential testing) |
| Branches, `switch` jump tables, recursion | Supported |
| Static fields, static constructors, closure generic statics | Supported |
| Arrays (SZ), element references, bounds checks | Supported (including struct arrays) |
| Struct copy semantics, `ref`/`out`, by-reference `this` | Supported |
| Interfaces, virtual calls, `base` calls, `is`/`as`, type casting | Supported |
| Generics (VM-side instantiation, constrained calls, generic statics) | Supported (interpreted types only) |
| Delegates, multicast, closures (display classes), events | Supported |
| Exceptions try/catch/finally, rethrows, across host/interpreted types | Supported |
| `async` methods over host-registered task types | Supported (closed result types) |
| `Nullable<T>` patterns | Partial (avoid in hot-update-style code pending re-testing) |
| `calli`, `localloc`, pointers/`Span`/ref struct/SIMD | Rejected |
| Exception filters, `ldtoken`, the `conv.ovf.*` family | Rejected |
| Generic virtual methods, calling host generic methods | Rejected (require static AOT instantiation) |

## Host bindings

- Only **explicitly registered** host members are callable from interpreted code; everything
  else fails — at runtime with `missing host binding`, and the build-time scan reports all
  missing items in its `requiredBindings` list.
- Binding identity is derived from signature hashes, stable across builds, and does not depend
  on runtime hashing.
- Basic semantics such as string concatenation, comparison, and basic `ToString` are provided
  through explicit bindings.

## IL Interpreter vs XTS

| | IL Interpreter | XTS |
|---|---|---|
| Hot-update language | C# | TypeScript |
| Execution | IL interpreted (built-in VM) | QuickJS (native library + versioned ABI) |
| Boundary | Host bindings registered explicitly | Host callbacks registered at build time |
| Best for | Logic hot updates reusing a C# codebase | Content-driven live-ops updates, TS teams |

Both follow the same design principle of "build-time validation + explicit boundaries": any
unsupported construct errors at build time instead of surfacing on player devices.

## Integration with the build pipeline

Interpreted assemblies are compiled, validated, and packaged into player content separately by
the build pipeline, used together with the profile mechanism described in
[Build & publish](../platforms/build-publish.md).
For publishing details on the HarmonyOS player see the
[HarmonyOS platform](../platforms/harmonyos.md).
