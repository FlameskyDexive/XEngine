using XEngine.Editor.GUI.Popups;
using XEngine.Editor.Inspector;
using XEngine.OrigamiUI;
using XEngine.PaperUI;
using XEngine.PaperUI.LayoutEngine;
using XEngine.Runtime;
using XEngine.Vector;

using Color = System.Drawing.Color;
using XEngine.Editor.Theming;

using XEngine.Editor.GUI;
namespace XEngine.Editor.Projects.Settings;

[ProjectSettings("Physics", EditorIcons.Atom, order: 20)]
public class PhysicsSettings : ProjectSettingsBase
{
    // Gravity
    public float GravityX = 0f;
    public float GravityY = -9.81f;
    public float GravityZ = 0f;

    // Solver
    public int SolverIterations = 8;
    public int RelaxIterations = 4;
    public int SubSteps = 2;

    // Behavior
    public bool AllowSleep = true;
    public bool UseMultithreading = true;
    public bool AutoSyncTransforms = true;

    // Materials and queries
    public AssetRef<PhysicsMaterial> DefaultMaterial;
    public float BounceThreshold = 1f;
    public bool QueriesHitTriggers = true;

    // Advanced
    public bool EnhancedDeterminism = false;
    public PhysicsThreadModel ThreadModel = PhysicsThreadModel.Regular;
    public bool EnableAuxiliaryContactPoints = true;
    public bool PersistentContactManifold = true;
    public float SpeculativeRelaxationFactor = 0.9f;
    public float SweepVelocityThreshold = 10f;

    // Collision matrix stored as 32 uints (bit rows)
    public uint[] CollisionMatrixRows = CreateDefaultCollisionMatrix();

    private static bool s_sceneHookRegistered;

    public override void Apply()
    {
        ApplyToScene(Runtime.Resources.Scene.Current);

        // Apply collision matrix (this is global, not per-scene)
        if (CollisionMatrixRows.Length == 32)
        {
            for (int i = 0; i < 32; i++)
                for (int j = 0; j < 32; j++)
                    CollisionMatrix.SetLayerCollision(i, j, (CollisionMatrixRows[i] & (1u << j)) != 0);
        }

        // Re-apply to any scene that loads after this point
        if (!s_sceneHookRegistered)
        {
            s_sceneHookRegistered = true;
            Runtime.Resources.Scene.OnSceneLoaded += () =>
            {
                var s = EditorRegistries.GetSettings<PhysicsSettings>();
                s.ApplyToScene(Runtime.Resources.Scene.Current);
            };
        }
    }

    private void ApplyToScene(Runtime.Resources.Scene scene)
    {
        if (scene == null) return;
        scene.Physics.Gravity = new Float3(GravityX, GravityY, GravityZ);
        scene.Physics.SolverIterations = SolverIterations;
        scene.Physics.RelaxIterations = RelaxIterations;
        scene.Physics.Substep = SubSteps;
        scene.Physics.AllowSleep = AllowSleep;
        scene.Physics.UseMultithreading = UseMultithreading;
        scene.Physics.AutoSyncTransforms = AutoSyncTransforms;
        scene.Physics.EnhancedDeterminism = EnhancedDeterminism;
        scene.Physics.ThreadModel = ThreadModel;
        scene.Physics.EnableAuxiliaryContactPoints = EnableAuxiliaryContactPoints;
        scene.Physics.PersistentContactManifold = PersistentContactManifold;
        scene.Physics.SpeculativeRelaxationFactor = SpeculativeRelaxationFactor;
        scene.Physics.SweepVelocityThreshold = SweepVelocityThreshold;
        scene.Physics.BounceThreshold = BounceThreshold;
        scene.Physics.QueriesHitTriggers = QueriesHitTriggers;
        scene.Physics.DefaultMaterial = DefaultMaterial.Res;
        scene.Physics2D.Gravity = new Float2(GravityX, GravityY);
        scene.Physics2D.AutoSyncTransforms = AutoSyncTransforms;
        scene.Physics2D.QueriesHitTriggers = QueriesHitTriggers;
    }

    public override void ResetToDefaults()
    {
        GravityX = 0; GravityY = -9.81f; GravityZ = 0;
        SolverIterations = 8;
        RelaxIterations = 4;
        SubSteps = 2;
        AllowSleep = true;
        UseMultithreading = true;
        AutoSyncTransforms = true;
        EnhancedDeterminism = false;
        ThreadModel = PhysicsThreadModel.Regular;
        EnableAuxiliaryContactPoints = true;
        PersistentContactManifold = true;
        SpeculativeRelaxationFactor = 0.9f;
        SweepVelocityThreshold = 10f;
        DefaultMaterial = default;
        BounceThreshold = 1f;
        QueriesHitTriggers = true;
        CollisionMatrixRows = CreateDefaultCollisionMatrix();
    }

    private static uint[] CreateDefaultCollisionMatrix()
    {
        var rows = new uint[32];
        for (int i = 0; i < 32; i++) rows[i] = uint.MaxValue; // all collide
        return rows;
    }

    public override void OnGUI(Paper paper, float width)
    {
        var font = EditorTheme.DefaultFont;
        if (font == null) return;

        // Gravity
        Origami.Header(paper, "phys_h_grav", $"{EditorIcons.Atom}  {XEngine.Rosetta.Loc.Get("settings.physics.gravity")}").Underline().Show();

        EditorGUI.Row(paper, "phys_gravity", XEngine.Rosetta.Loc.Get("settings.physics.gravity"), () =>
            Origami.Float3Field(paper, "phys_gravity_vf", new Float3(GravityX, GravityY, GravityZ),
                v => { GravityX = v.X; GravityY = v.Y; GravityZ = v.Z; EditorRegistries.SaveSettings(); }).Show());

        paper.Box("phys_sp1").Height(8);

        // Solver
        Origami.Header(paper, "phys_h_solver", XEngine.Rosetta.Loc.Get("settings.physics.solver")).Underline().Show();

        EditorGUI.SettingsIntSlider(paper, "phys_solver_iter", XEngine.Rosetta.Loc.Get("settings.physics.solver_iterations"), SolverIterations, 1, 32, v => SolverIterations = v);
        EditorGUI.SettingsIntSlider(paper, "phys_relax_iter", XEngine.Rosetta.Loc.Get("settings.physics.relax_iterations"), RelaxIterations, 1, 16, v => RelaxIterations = v);
        EditorGUI.SettingsIntSlider(paper, "phys_substeps", XEngine.Rosetta.Loc.Get("settings.physics.sub_steps"), SubSteps, 1, 16, v => SubSteps = v);

        paper.Box("phys_sp2").Height(8);

        // Behavior
        Origami.Header(paper, "phys_h_behavior", XEngine.Rosetta.Loc.Get("settings.physics.behavior")).Underline().Show();

        EditorGUI.SettingsCheckbox(paper, "phys_sleep", XEngine.Rosetta.Loc.Get("settings.physics.allow_sleep"), AllowSleep, v => AllowSleep = v);
        EditorGUI.SettingsCheckbox(paper, "phys_mt", XEngine.Rosetta.Loc.Get("settings.physics.use_multithreading"), UseMultithreading, v => UseMultithreading = v);
        EditorGUI.SettingsCheckbox(paper, "phys_sync", XEngine.Rosetta.Loc.Get("settings.physics.auto_sync_transforms"), AutoSyncTransforms, v => AutoSyncTransforms = v);

        paper.Box("phys_sp_mat").Height(8);

        // Materials and queries
        Origami.Header(paper, "phys_h_mat", XEngine.Rosetta.Loc.Get("settings.physics.materials_queries")).Underline().Show();

        DrawDefaultMaterial(paper, font);
        EditorGUI.SettingsSliderField(paper, "phys_bounce", XEngine.Rosetta.Loc.Get("settings.physics.bounce_threshold"), BounceThreshold, 0f, 10f, v => BounceThreshold = v);
        EditorGUI.SettingsCheckbox(paper, "phys_qtrig", XEngine.Rosetta.Loc.Get("settings.physics.queries_hit_triggers"), QueriesHitTriggers, v => QueriesHitTriggers = v);

        paper.Box("phys_sp_adv").Height(8);

        // Advanced
        Origami.Header(paper, "phys_h_adv", XEngine.Rosetta.Loc.Get("settings.physics.advanced")).Underline().Show();

        EditorGUI.SettingsCheckbox(paper, "phys_determ", XEngine.Rosetta.Loc.Get("settings.physics.enhanced_determinism"), EnhancedDeterminism, v => EnhancedDeterminism = v);
        EditorGUI.SettingsCheckbox(paper, "phys_thread", XEngine.Rosetta.Loc.Get("settings.physics.persistent_thread_model"),
            ThreadModel == PhysicsThreadModel.Persistent,
            v => ThreadModel = v ? PhysicsThreadModel.Persistent : PhysicsThreadModel.Regular);
        EditorGUI.SettingsCheckbox(paper, "phys_auxcp", XEngine.Rosetta.Loc.Get("settings.physics.auxiliary_contact_points"), EnableAuxiliaryContactPoints, v => EnableAuxiliaryContactPoints = v);
        EditorGUI.SettingsCheckbox(paper, "phys_persist", XEngine.Rosetta.Loc.Get("settings.physics.persistent_contact_manifold"), PersistentContactManifold, v => PersistentContactManifold = v);
        EditorGUI.SettingsSliderField(paper, "phys_specrelax", XEngine.Rosetta.Loc.Get("settings.physics.speculative_relaxation_factor"), SpeculativeRelaxationFactor, 0f, 1f, v => SpeculativeRelaxationFactor = v);
        EditorGUI.SettingsSliderField(paper, "phys_sweepvel", XEngine.Rosetta.Loc.Get("settings.physics.sweep_velocity_threshold"), SweepVelocityThreshold, 0f, 100f, v => SweepVelocityThreshold = v);

        paper.Box("phys_sp3").Height(8);

        // Collision Matrix
        Origami.Header(paper, "phys_h_coll", XEngine.Rosetta.Loc.Get("settings.physics.layer_collision_matrix")).Underline().Show();

        DrawCollisionMatrix(paper, font, width);
    }

    /// <summary>
    /// A read-only name plus a picker button, for the material colliders fall back to.
    /// </summary>
    /// <remarks>
    /// Hand-rolled rather than reusing the inspector's <c>AssetRefPropertyEditor</c>, because that drawer
    /// is driven by a <c>PropertyGrid</c> and this panel builds its rows directly.
    /// </remarks>
    private void DrawDefaultMaterial(Paper paper, Scribe.FontFile font)
    {
        PhysicsMaterial current = DefaultMaterial.Res;
        string name = current != null ? current.Name : "None";

        EditorGUI.SettingsRow(paper, "phys_defmat", "Default Material", () =>
        {
            using (paper.Row("phys_defmat_row").Height(20).Enter())
            {
                paper.Box("phys_defmat_name")
                    .Width(UnitValue.Stretch()).Height(20).Clip().IsNotInteractable()
                    .Text(name, font)
                    .TextColor(current != null ? EditorTheme.Ink500 : EditorTheme.Ink200)
                    .FontSize(EditorTheme.FontSize).Alignment(TextAlignment.MiddleLeft);

                paper.Box("phys_defmat_pick")
                    .Width(18).Height(18).Rounded(4)
                    .Text(EditorIcons.CircleDot, font).TextColor(EditorTheme.Ink200)
                    .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                    .Hovered.BackgroundColor(EditorTheme.Hover).End()
                    .OnClick((object)null, (_, e) =>
                    {
                        e.StopPropagation();
                        SelectorModal.Open("Select PhysicsMaterial", typeof(PhysicsMaterial), SelectorTabs.Assets,
                            asset =>
                            {
                                DefaultMaterial = new AssetRef<PhysicsMaterial>(asset as PhysicsMaterial);
                                EditorRegistries.SaveSettings();
                                Apply();
                            });
                    });

                if (current != null)
                {
                    paper.Box("phys_defmat_clear")
                        .Width(18).Height(18).Rounded(4)
                        .Text(EditorIcons.X, font).TextColor(EditorTheme.Ink200)
                        .FontSize(12f).Alignment(TextAlignment.MiddleCenter)
                        .Hovered.BackgroundColor(EditorTheme.Hover).End()
                        .OnClick((object)null, (_, e) =>
                        {
                            e.StopPropagation();
                            DefaultMaterial = default;
                            EditorRegistries.SaveSettings();
                            Apply();
                        });
                }
            }
        });
    }

    private void DrawCollisionMatrix(Paper paper, Scribe.FontFile font, float width)
    {
        // Only show layers that have names
        var layers = TagLayerManager.GetLayers();
        var activeIndices = new System.Collections.Generic.List<int>();
        for (int i = 0; i < layers.Count && i < 32; i++)
            if (!string.IsNullOrEmpty(layers[i]))
                activeIndices.Add(i);

        if (activeIndices.Count == 0) return;

        float cellSize = 18f;
        float labelW = 100f;

        // Header row with rotated labels (just show abbreviated names)
        using (paper.Row("phys_cm_hdr").Height(cellSize).ChildLeft(labelW).RowBetween(1).Enter())
        {
            foreach (int j in activeIndices)
            {
                paper.Box($"phys_cmh_{j}")
                    .Size(cellSize, cellSize)
                    .Text(layers[j].Length > 2 ? layers[j][..2] : layers[j], font)
                    .TextColor(EditorTheme.Ink400)
                    .FontSize(8f).Alignment(TextAlignment.MiddleCenter);
            }
        }

        // Matrix rows
        foreach (int i in activeIndices)
        {
            using (paper.Row($"phys_cmr_{i}").Height(cellSize).RowBetween(1).Enter())
            {
                paper.Box($"phys_cml_{i}")
                    .Width(labelW).Height(cellSize)
                    .Text(layers[i], font).TextColor(EditorTheme.Ink400)
                    .FontSize(EditorTheme.FontSizeSmall).Alignment(TextAlignment.MiddleRight);

                foreach (int j in activeIndices)
                {
                    if (j < i)
                    {
                        // Below diagonal mirror, don't show
                        paper.Box($"phys_cmc_{i}_{j}").Size(cellSize, cellSize);
                        continue;
                    }

                    int ci = i, cj = j;
                    bool collides = CollisionMatrixRows.Length == 32 && (CollisionMatrixRows[i] & (1u << j)) != 0;

                    paper.Box($"phys_cmc_{i}_{j}")
                        .Size(cellSize, cellSize)
                        .BackgroundColor(collides ? Color.FromArgb(255, 60, 160, 60) : EditorTheme.Ink100)
                        .Rounded(2)
                        .Hovered.BackgroundColor(collides ? Color.FromArgb(255, 80, 180, 80) : EditorTheme.Ink200).End()
                        .OnClick((ci, cj), (pair, _) =>
                        {
                            bool current = (CollisionMatrixRows[pair.ci] & (1u << pair.cj)) != 0;
                            bool newVal = !current;
                            // Set symmetric
                            if (newVal)
                            {
                                CollisionMatrixRows[pair.ci] |= (1u << pair.cj);
                                CollisionMatrixRows[pair.cj] |= (1u << pair.ci);
                            }
                            else
                            {
                                CollisionMatrixRows[pair.ci] &= ~(1u << pair.cj);
                                CollisionMatrixRows[pair.cj] &= ~(1u << pair.ci);
                            }
                            EditorRegistries.SaveSettings();
                        });
                }
            }
        }
    }
}
