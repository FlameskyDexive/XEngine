# XEngine ECS Physics 2D

Optional XEngine DOTS package. Install it explicitly or through com.xengine.feature.dots.

The package bridges ECS bodies to the existing Box2D.NET world. `PhysicsWorld2DBridge` keeps
backend ids private, forwards optional collider/material/layer metadata, maps contact and
trigger events into ECS dynamic buffers, and exposes pooled `Raycast` and `OverlapCircle`
queries when the backend implements the corresponding interfaces.

Trigger buffers include `PhysicsTriggerEventPhase2D.Begin`, `Stay`, and `End`.
The bridge canonicalizes backend pairs, so one backend contact produces one
phase per entity pair and publishes it to both entities.

