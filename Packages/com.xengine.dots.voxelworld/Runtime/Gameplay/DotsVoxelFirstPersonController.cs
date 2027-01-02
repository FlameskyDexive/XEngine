using System;
using XEngine.Runtime;
using XEngine.Vector;

namespace XEngine.Dots.VoxelWorld;

/// <summary>
/// Full Minecraft interactive Sandbox, Hang-Glider &amp; Survival controller:
/// - Hang-Glider flight ([G] deploy/stow, [V] 3rd/1st camera, W/S dive/climb, A/D bank, Space thermal boost)
/// - Survival &amp; Creative walking/flying ([M] Survival/Creative toggle, [F] Fly in Creative)
/// - Hold-to-Mine with 0..9 break cracks, tool harvest tiers, durability &amp; magnetic item pickup
/// - Melee sword combat vs night Zombies &amp; Skeletons, Eating food, Doors, Crafting Table ([E]/[C]), Furnace ([Q])
/// - Dynamic Weather ([R]), Quick-Save ([F6]) / Quick-Load ([F9]), TNT ([T]), Tiers ([F1..F3]), HUD ([F4]), Sun ([F5])
/// </summary>
public sealed class DotsVoxelFirstPersonController
{
    public Float3 FootPosition;
    public Float3 Velocity;
    public float YawDegrees;
    public float PitchDegrees = -12f;
    public float RollDegrees;
    public bool FlyMode = true;
    public bool GliderMode = true;
    public bool ThirdPersonCamera = true;
    public bool Grounded;
    public int SelectedHotbarIndex;
    public bool HudVisible = true;

    public float WalkSpeed = 8.5f;
    public float FlySpeed = 28f;
    public float GliderCruiseSpeed = 42f;
    public float GliderAirspeed = 40f;
    public float SprintMultiplier = 1.65f;
    public float LookSensitivity = 0.16f;
    public float ReachDistance = 7.5f;
    public bool EquipPickaxe;

    private float _swingProgress;
    private float _walkBobPhase;
    private float _stepSfxTimer;
    private Float3 _smoothChasePos;
    private Float3 _smoothChaseLook;
    private bool _chaseInitialized;

    public Float3 EyePosition => new(FootPosition.X, FootPosition.Y + 1.62f, FootPosition.Z);
    public VoxelId SelectedBlock => VoxelCatalog.HotbarBlocks[Math.Clamp(SelectedHotbarIndex, 0, VoxelCatalog.HotbarBlocks.Length - 1)];

    public void Update(DotsVoxelWorldHost host, Camera camera, float dt)
    {
        host.Inventory.SelectedHotbarIndex = SelectedHotbarIndex;

        // 1. Crafting / Furnace Panel quick keys when open
        if (Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.C))
        {
            host.CraftingPanelOpen = !host.CraftingPanelOpen;
            if (host.CraftingPanelOpen) host.Mining.Reset();
        }

        if (host.CraftingPanelOpen)
        {
            for (int i = 0; i < 9; i++)
            {
                if (Input.GetKeyDown(KeyCode.Number1 + i))
                {
                    if (VoxelCraftingBook.TryCraft(host.Inventory, i, nearCraftingTable: true))
                    {
                        host.Audio.Play(VoxelSfxKind.CraftSuccess, 0.75f, 1.0f);
                        host.ShowToast($"Crafted {VoxelCraftingBook.Recipes[i].Name}!");
                    }
                    else
                    {
                        host.ShowToast($"Need materials for {VoxelCraftingBook.Recipes[i].Name}");
                    }
                }
            }
            if (Input.GetKeyDown(KeyCode.Q))
            {
                int taken = host.ActiveFurnace.CollectOutput(host.Inventory);
                bool loaded = host.ActiveFurnace.TryLoadFromInventory(host.Inventory);
                if (taken > 0) { host.Audio.Play(VoxelSfxKind.ItemPickup, 0.7f, 1.1f); host.ShowToast($"Collected {taken} smelted item(s)!"); }
                else if (loaded) { host.Audio.Play(VoxelSfxKind.PlaceBlock, 0.65f, 1.0f); host.ShowToast("Loaded Furnace with ore & fuel!"); }
            }
        }
        else
        {
            // Normal hotbar selection (keys 1-9)
            for (int i = 0; i < VoxelInventory.HotbarSize; i++)
            {
                if (Input.GetKeyDown(KeyCode.Number1 + i))
                {
                    SelectedHotbarIndex = i;
                    host.Inventory.SelectedHotbarIndex = i;
                    EquipPickaxe = false;
                }
            }
        }

        // 2. Mode, Weather, Persistence & Tier hotkeys
        if (Input.GetKeyDown(KeyCode.M))
        {
            host.Inventory.CreativeMode = !host.Inventory.CreativeMode;
            host.EnableSurvivalLoop = true;
            if (!host.Inventory.CreativeMode)
            {
                GliderMode = false;
                FlyMode = false;
                host.ShowToast("Mode: SURVIVAL (Hold LMB to mine, RMB eat/craft/place, M to toggle)");
            }
            else
            {
                FlyMode = true;
                host.ShowToast("Mode: CREATIVE (Instant break, unlimited blocks, F to fly)");
            }
        }
        if (Input.GetKeyDown(KeyCode.R))
        {
            VoxelWeatherKind w = host.Weather.CycleWeather();
            host.ShowToast($"Weather: {w}");
        }
        if (Input.GetKeyDown(KeyCode.F6))
            host.QuickSave(FootPosition, YawDegrees, PitchDegrees);
        if (Input.GetKeyDown(KeyCode.F9) && host.QuickLoad(out var loadedState))
        {
            FootPosition = loadedState.PlayerPos;
            YawDegrees = loadedState.PlayerYaw;
            PitchDegrees = loadedState.PlayerPitch;
            SelectedHotbarIndex = host.Inventory.SelectedHotbarIndex;
        }
        if (Input.GetKeyDown(KeyCode.G))
        {
            GliderMode = !GliderMode;
            if (GliderMode)
            {
                FlyMode = true;
                ThirdPersonCamera = true;
                GliderAirspeed = MathF.Max(GliderAirspeed, 34f);
            }
        }
        if (Input.GetKeyDown(KeyCode.V)) ThirdPersonCamera = !ThirdPersonCamera;
        if (Input.GetKeyDown(KeyCode.F) && host.Inventory.CreativeMode) { FlyMode = !FlyMode; if (!FlyMode) GliderMode = false; }
        if (Input.GetKeyDown(KeyCode.F1)) host.SetTier(VoxelWorldTier.PlayableDefault);
        if (Input.GetKeyDown(KeyCode.F2)) host.SetTier(VoxelWorldTier.LargeWorldStress);
        if (Input.GetKeyDown(KeyCode.F3)) host.SetTier(VoxelWorldTier.ExtremeFlythrough);
        if (Input.GetKeyDown(KeyCode.F4)) HudVisible = !HudVisible;
        if (Input.GetKeyDown(KeyCode.F5)) host.TimeOfDay = (host.TimeOfDay + 0.18f) % 1.0f;
        if (Input.GetKeyDown(KeyCode.F7))
            host.CycleGraphicsPreset(camera);

        // 3. Mouse look + keyboard steering
        Float2 mouseDelta = Input.MouseDelta;
        float turnInput = 0f;
        if (Input.CursorLocked || Input.GetMouseButton(2))
        {
            YawDegrees += mouseDelta.X * LookSensitivity;
            PitchDegrees = Math.Clamp(PitchDegrees - mouseDelta.Y * LookSensitivity, -75f, 75f);
            turnInput += Math.Clamp(mouseDelta.X * 0.08f, -1f, 1f);
        }
        if (Input.GetKey(KeyCode.Left)) { YawDegrees -= 85f * dt; turnInput -= 1f; }
        if (Input.GetKey(KeyCode.Right)) { YawDegrees += 85f * dt; turnInput += 1f; }
        if (Input.GetKey(KeyCode.Up)) PitchDegrees = Math.Clamp(PitchDegrees + 60f * dt, -75f, 75f);
        if (Input.GetKey(KeyCode.Down)) PitchDegrees = Math.Clamp(PitchDegrees - 60f * dt, -75f, 75f);

        Float2 wasd = Input.GetWASD();
        bool sprint = Input.GetKey(KeyCode.ShiftLeft) || Input.GetKey(KeyCode.ShiftRight);

        if (GliderMode)
        {
            float steer = Math.Clamp(wasd.X + turnInput, -1f, 1f);
            YawDegrees += steer * 68f * dt;
            float targetRoll = -steer * 30f;
            RollDegrees += (targetRoll - RollDegrees) * Math.Clamp(dt * 6.5f, 0f, 1f);

            if (MathF.Abs(wasd.Y) > 0.05f)
                PitchDegrees = Math.Clamp(PitchDegrees - wasd.Y * 42f * dt, -42f, 34f);

            float pitchRadG = PitchDegrees * (MathF.PI / 180f);
            float yawRadG = YawDegrees * (MathF.PI / 180f);

            float targetSpeed = GliderCruiseSpeed * (sprint ? 1.35f : 1f) - MathF.Sin(pitchRadG) * 26f;
            if (Input.GetKey(KeyCode.Space))
            {
                targetSpeed += 14f;
                PitchDegrees = Math.Clamp(PitchDegrees + 32f * dt, -42f, 32f);
            }
            GliderAirspeed += (Math.Clamp(targetSpeed, 22f, 68f) - GliderAirspeed) * Math.Clamp(dt * 2.8f, 0f, 1f);

            Float3 fwdG = Float3.Normalize(new Float3(
                MathF.Sin(yawRadG) * MathF.Cos(pitchRadG),
                MathF.Sin(pitchRadG),
                MathF.Cos(yawRadG) * MathF.Cos(pitchRadG)));

            FootPosition += fwdG * (GliderAirspeed * dt);
            int groundY = host.WorldMap.GetSurfaceHeight((int)MathF.Floor(FootPosition.X), (int)MathF.Floor(FootPosition.Z));
            FootPosition.Y = Math.Clamp(FootPosition.Y, groundY + 4.5f, VoxelCoords.WorldHeight + 35f);
            Velocity = fwdG * GliderAirspeed;

            float rollRadG = RollDegrees * (MathF.PI / 180f);
            host.GliderRenderer.Visible = ThirdPersonCamera;
            host.GliderRenderer.UpdatePose(FootPosition, yawRadG, pitchRadG, rollRadG, GliderAirspeed, dt);

            if (ThirdPersonCamera)
            {
                Float3 flatFwd = Float3.Normalize(new Float3(MathF.Sin(yawRadG), 0f, MathF.Cos(yawRadG)));
                Float3 desiredCamPos = FootPosition - flatFwd * 7.4f + new Float3(0f, 2.8f, 0f);
                Float3 desiredLook = FootPosition + flatFwd * 24f + new Float3(0f, -3.2f + MathF.Sin(pitchRadG) * 4.0f, 0f);
                if (!_chaseInitialized)
                {
                    _smoothChasePos = desiredCamPos;
                    _smoothChaseLook = desiredLook;
                    _chaseInitialized = true;
                }
                else
                {
                    float alpha = 1f - MathF.Exp(-dt * 7.5f);
                    _smoothChasePos += (desiredCamPos - _smoothChasePos) * alpha;
                    _smoothChaseLook += (desiredLook - _smoothChaseLook) * alpha;
                }
                camera.Transform.Position = _smoothChasePos;
                camera.Transform.LookAt(_smoothChaseLook, Float3.UnitY);
                host.SkyAndHeldRenderer.ShowHeldItem = false;
            }
            else
            {
                _chaseInitialized = false;
                camera.Transform.Position = FootPosition + new Float3(0f, -0.35f, 0f);
                camera.Transform.LookAt(FootPosition + fwdG * 20f, Float3.UnitY);
                host.SkyAndHeldRenderer.ShowHeldItem = false;
            }

            host.BlockHighlightRenderer.SetTarget(false, default);
            host.BlockHighlightRenderer.SetBreakStage(false, default, -1);
            host.HandLightEnabled = true;
            host.HandLightPosition = FootPosition + fwdG * 1.4f;
            host.HandLightRadius = 24.0f;
            host.HandLightIntensity = 1.15f;
            return;
        }

        // First-Person Walking / Survival / Creative Mode
        _chaseInitialized = false;
        host.GliderRenderer.Visible = false;
        RollDegrees = 0f;

        float yawRad = YawDegrees * (MathF.PI / 180f);
        float pitchRad = PitchDegrees * (MathF.PI / 180f);
        Float3 forward = new(
            MathF.Sin(yawRad) * MathF.Cos(pitchRad),
            MathF.Sin(pitchRad),
            MathF.Cos(yawRad) * MathF.Cos(pitchRad));
        Float3 flatForward = Float3.Normalize(new Float3(MathF.Sin(yawRad), 0f, MathF.Cos(yawRad)));
        Float3 right = new(MathF.Cos(yawRad), 0f, -MathF.Sin(yawRad));

        bool effectiveFly = FlyMode && host.Inventory.CreativeMode;
        float speed = (effectiveFly ? FlySpeed : WalkSpeed) * (sprint ? SprintMultiplier : 1f);
        Float3 moveDir = flatForward * wasd.Y + right * wasd.X;
        float moveLen = Float3.Length(moveDir);
        if (moveLen > 1e-4f) moveDir /= moveLen;

        VoxelWorldMapReader reader = host.WorldMap.AsReader();
        if (effectiveFly)
        {
            float vertical = (Input.GetKey(KeyCode.Space) ? 1f : 0f) - (Input.GetKey(KeyCode.ControlLeft) ? 1f : 0f);
            FootPosition += (moveDir + new Float3(0f, vertical, 0f)) * (speed * dt);
            FootPosition.Y = Math.Clamp(FootPosition.Y, 4f, VoxelCoords.WorldHeight + 60f);
            Velocity = Float3.Zero;
        }
        else
        {
            Velocity.X = moveDir.X * speed;
            Velocity.Z = moveDir.Z * speed;
            byte feetBlk = reader.GetVoxel((int)MathF.Floor(FootPosition.X), (int)MathF.Floor(FootPosition.Y + 0.2f), (int)MathF.Floor(FootPosition.Z));
            bool inWater = VoxelCatalog.IsWater(feetBlk);

            if (inWater)
            {
                if (Input.GetKey(KeyCode.Space)) Velocity.Y = 4.5f;
                else Velocity.Y = MathF.Max(-4.0f, Velocity.Y - 6.0f * dt);
            }
            else
            {
                if (Grounded && Input.GetKeyDown(KeyCode.Space))
                {
                    Velocity.Y = 8.4f;
                    Grounded = false;
                }
                Velocity.Y = MathF.Max(-30f, Velocity.Y - 24f * dt);
            }

            VoxelGridCollision.MoveAndCollide(in reader, ref FootPosition, ref Velocity, 0.32f, 1.78f, dt, out Grounded);
        }

        // Update Survival Vitals (fall damage, drowning, lava/campfire burn, hunger & regen, respawn)
        if (host.Vitals.Update(in reader, FootPosition, Grounded, host.Inventory.CreativeMode || effectiveFly, sprint && moveLen > 0.1f, dt))
            host.Audio.Play(VoxelSfxKind.PlayerHurt, 0.8f, 1.0f);

        if (host.Vitals.IsDead)
        {
            host.Vitals.Respawn();
            FootPosition = host.SpawnPoint;
            Velocity = Float3.Zero;
            host.ShowToast("You died! Respawned at Village Sanctuary.");
        }

        camera.Transform.Position = EyePosition;
        camera.Transform.LookAt(EyePosition + forward * 10f, Float3.UnitY);

        if (moveLen > 0.1f && Grounded && !effectiveFly)
        {
            _walkBobPhase += dt * (sprint ? 12f : 8f);
            _stepSfxTimer -= dt;
            if (_stepSfxTimer <= 0f)
            {
                _stepSfxTimer = sprint ? 0.26f : 0.38f;
                host.Audio.Play(VoxelSfxKind.Footstep, 0.25f, 0.9f + (moveLen * 0.15f));
            }
        }
        if (_swingProgress > 0f) _swingProgress = MathF.Max(0f, _swingProgress - dt * 4.5f);

        // Held 3D item viewmodel mapped directly to active VoxelInventory slot!
        VoxelItemId heldItem = host.Inventory.SelectedItem;
        VoxelHeldItemKind heldKind = heldItem switch
        {
            VoxelItemId.WoodenPickaxe or VoxelItemId.StonePickaxe or VoxelItemId.IronPickaxe or VoxelItemId.DiamondPickaxe => VoxelHeldItemKind.DiamondPickaxe,
            VoxelItemId.IronSword or VoxelItemId.DiamondSword => VoxelHeldItemKind.DiamondSword,
            VoxelItemId.Torch => VoxelHeldItemKind.Torch,
            VoxelItemId.WaterBucket => VoxelHeldItemKind.WaterBucket,
            VoxelItemId.Lantern => VoxelHeldItemKind.Lantern,
            VoxelItemId.Bread or VoxelItemId.Apple or VoxelItemId.CookedMutton or VoxelItemId.RawMutton => VoxelHeldItemKind.Bread,
            VoxelItemId.None => VoxelHeldItemKind.None,
            _ => VoxelHeldItemKind.BlockCube,
        };

        host.SkyAndHeldRenderer.ShowHeldItem = heldKind != VoxelHeldItemKind.None;
        host.SkyAndHeldRenderer.HeldItem = heldKind;
        host.SkyAndHeldRenderer.WalkBobPhase = _walkBobPhase;
        host.SkyAndHeldRenderer.SwingProgress = _swingProgress;

        bool emitsLight = VoxelItemCatalog.IsPlaceableBlock(heldItem, out VoxelId heldBlock) && VoxelCatalog.GetLightEmission((byte)heldBlock) >= 12;
        host.HandLightEnabled = emitsLight;
        if (emitsLight)
        {
            host.HandLightPosition = EyePosition + forward * 0.45f + right * 0.25f;
            host.HandLightRadius = VoxelCatalog.GetLightEmission((byte)heldBlock) + 1.5f;
        }

        // Targeted 3D MC block wireframe outline + 0..9 progressive mining cracks!
        bool hasTarget = VoxelDda.Raycast(in reader, EyePosition, forward, ReachDistance, out VoxelRaycastHit targetHit);
        host.BlockHighlightRenderer.SetTarget(hasTarget, targetHit.HitCell);

        // LMB: Melee combat first, then hold-to-mine progressive break cracks!
        bool attackClicked = Input.GetMouseButtonDown(0);
        bool holdingDig = Input.GetMouseButton(0) && !host.CraftingPanelOpen;

        if (attackClicked && !host.CraftingPanelOpen)
        {
            _swingProgress = 1f;
            int dmg = VoxelItemCatalog.GetWeaponAttackDamage(heldItem);
            if (host.EcosystemSimulator.TryMeleeAttackMob(host.EcsWorld.EntityManager, EyePosition, forward, 4.2f, dmg, out Float3 mobHit, out bool killed, out byte hitSpecies))
            {
                host.Audio.Play(VoxelSfxKind.SwordSwing, 0.55f, 1.0f);
                host.Audio.Play(VoxelSfxKind.MobHurt, 0.75f, killed ? 0.85f : 1.05f);
                host.ParticleRenderer.EmitBlockBreakBurst(mobHit, hitSpecies >= 4 ? VoxelId.MossBlock : VoxelId.Brick, 10);
                host.Inventory.DamageSelectedTool(1);
                host.Vitals.AddExhaustion(0.15f);
                if (killed)
                {
                    host.Vitals.AddXp(0.35f);
                    if (hitSpecies == 0) host.Inventory.AddItem(VoxelItemId.RawMutton, 2);
                    host.ShowToast(hitSpecies == 4 ? "Slain Night Zombie (+XP)!" : (hitSpecies == 5 ? "Slain Night Skeleton (+XP)!" : "Mob defeated (+XP)!"));
                }
                holdingDig = false;
            }
        }

        bool finishedBreak = host.Mining.UpdateMining(holdingDig, hasTarget, in targetHit, heldItem, host.Inventory.CreativeMode, dt, out bool chipPulse);
        if (chipPulse && hasTarget)
        {
            _swingProgress = 0.75f;
            Float3 hitCenter = new(targetHit.HitCell.X + 0.5f, targetHit.HitCell.Y + 0.5f, targetHit.HitCell.Z + 0.5f);
            host.ParticleRenderer.EmitBlockBreakBurst(hitCenter, targetHit.Block, 5);
            host.Audio.Play(VoxelProceduralAudio.ResolveDigSfx(targetHit.Block), 0.45f, 0.95f);
        }
        host.BlockHighlightRenderer.SetBreakStage(host.Mining.IsMining, host.Mining.TargetCell, host.Mining.CrackStage);

        if (finishedBreak && hasTarget)
        {
            _swingProgress = 1f;
            if (host.EditController.TryBreakCellWithTool(host.EcsWorld.EntityManager, targetHit.HitCell, heldItem, host.Inventory.CreativeMode, out VoxelId broken, out _))
            {
                host.Audio.Play(VoxelProceduralAudio.ResolveDigSfx(broken), 0.8f, 0.82f);
                host.Inventory.DamageSelectedTool(1);
                host.Vitals.AddExhaustion(0.08f);
                if (broken is VoxelId.CoalOre or VoxelId.DiamondOre or VoxelId.EmeraldOre or VoxelId.RedstoneOre)
                    host.Vitals.AddXp(0.28f);
            }
        }

        // RMB: Eat food, open Crafting Table / Furnace, toggle Oak Door, or Place block!
        if (Input.GetMouseButtonDown(1) && !host.CraftingPanelOpen)
        {
            _swingProgress = 1f;

            if (VoxelItemCatalog.IsEdible(heldItem, out _, out _) && host.Vitals.TryEat(heldItem))
            {
                host.Inventory.ConsumeSelected(1);
                host.Audio.Play(VoxelSfxKind.EatCrunch, 0.75f, 1.0f);
                host.ShowToast($"Ate {VoxelItemCatalog.GetDisplayName(heldItem)} (+Hunger)");
            }
            else if (hasTarget && targetHit.Block == VoxelId.CraftingTable)
            {
                host.CraftingPanelOpen = true;
                host.ShowToast("Crafting Table opened (press 1-9 to craft, E to close)");
            }
            else if (hasTarget && (targetHit.Block == VoxelId.Furnace || targetHit.Block == VoxelId.FurnaceLit))
            {
                host.ActiveFurnace.HasWorldFurnace = true;
                host.ActiveFurnace.CellPosition = targetHit.HitCell;
                int taken = host.ActiveFurnace.CollectOutput(host.Inventory);
                bool loaded = host.ActiveFurnace.TryLoadFromInventory(host.Inventory);
                host.CraftingPanelOpen = true;
                host.Audio.Play(VoxelSfxKind.PlaceBlock, 0.65f, 1.05f);
                host.ShowToast(taken > 0 ? $"Furnace: collected {taken} smelted item(s)!" : (loaded ? "Furnace lit! Smelting ore & fuel..." : "Furnace opened (press Q to load/collect)"));
            }
            else if (hasTarget && VoxelCatalog.IsDoor((byte)targetHit.Block))
            {
                host.EditController.TryPlaceBlock(host.EcsWorld.EntityManager, EyePosition, forward, VoxelId.OakPlanks, ReachDistance, FootPosition, out _);
                host.Audio.Play(VoxelSfxKind.DoorToggle, 0.75f, 1.0f);
            }
            else if (VoxelItemCatalog.IsPlaceableBlock(heldItem, out VoxelId placeBlock))
            {
                if (host.EditController.TryPlaceBlock(host.EcsWorld.EntityManager, EyePosition, forward, placeBlock, ReachDistance, FootPosition, out _))
                {
                    host.Inventory.ConsumeSelected(1);
                    host.Audio.Play(VoxelSfxKind.PlaceBlock, 0.75f, 1.0f);
                }
            }
        }

        if (Input.GetKeyDown(KeyCode.T))
        {
            Int3 blastCenter = hasTarget ? targetHit.HitCell : VoxelCoords.WorldToVoxel(EyePosition + forward * 8f);
            host.EditController.TriggerTntExplosion(host.EcsWorld.EntityManager, blastCenter);
            host.Audio.Play(VoxelSfxKind.TntExplosion, 0.9f, 1.0f);
        }
    }
}
