# Changelog

## [0.2.8] - 2027-01-02

- Pin the patched 2D packages and their dependencies so the editor can index scripts and assembly definitions on a clean npm install.

## [0.2.7] - 2027-01-02

- Landing beyond the bridge or gate now advances the room without pulling the fox back to the entrance.

## 0.2.6

- Added clickable building signs, supplies, scouting and shrine blessings in Beacon Valley.
- Added wooden bridges, a parallax skyline, interactive props and a side-view Tilemap with one-way platforms.
- Approach the chest, land on the altar and walk through the gate. Tips fade without interrupting movement or combat.

## 0.2.5

- Added BeaconWorld, a 60 × 38 Tilemap with four landmarks, click-to-travel navigation and an overview.
- Enter the existing side-scrolling dungeon and return to the gate without writing a save slot.

## 0.2.4

- Preserve the direction of a quick mouse attack when the button is released between physics ticks.

## 0.2.3

- Added mouse controls, clickable objectives and an in-game guide to all three Beacon Keep scenes.
- Extended the side-view route to 40 world units with a tracking camera, one-way platforms and midair combat.

## 0.2.2

- Replaced the Beacon Keep character markers with 25 illustrated poses on one shared sprite sheet. Attack frames follow combat timing.
- Enabled movement during exploration, added arrow keys and made manual input take over from the demo.

## 0.2.1

- Added the complete Beacon Keep campaign to the 2D Feature Samples tab. One import includes three scenes and their editable scripts.
- Added 2D Levels and Progression.
- Added 2D Combat and its GAS, Input System and Camera Rig dependencies.
- Added 2D Encounters with NodePlay tasks, navigation, pooled enemy waves and Twin Arenas.

## 0.2.0

- Includes 2D Animation and 2D Aseprite Importer 0.2.0 with character animation and tag-based clip generation.
- Installs Tilemap 0.2.0 and 2D Navigation 0.1.0 together with the other 2D packages. Grid remains built in.

## [0.1.0] - 2026-08-14

- First `com.xengine.feature.2d` 0.1.0 release: depends on every `com.xengine.2d.*` subpackage at 0.1.0, including SpriteShape bake.
- Official optional meta-package (`installByDefault: false`). Install pulls every `com.xengine.2d.*` subpackage; core Common/Sprite stay built-in.
