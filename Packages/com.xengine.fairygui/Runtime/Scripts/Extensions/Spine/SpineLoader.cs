// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License), adapted for XEngine's com.xengine.spine package.

#if FAIRYGUI_SPINE

using System;
using System.Collections.Generic;

using Spine;

using XEngine.Runtime;
using XEngine.Runtime.Resources;
using XEngine.Spine;
using XEngine.Vector;

namespace FairyGUI
{
    public partial class GLoader3D
    {
        public static Action<SkeletonAnimation>? CustomSpineDestroyMethod;

        private SkeletonAnimation? _spineAnimation;

        public SkeletonAnimation? spineAnimation => _spineAnimation;

        public void SetSpine(SkeletonDataAsset asset)
        {
            if (_contentItem != null)
                SetSpine(asset, _contentItem.width, _contentItem.height, _contentItem.skeletonAnchor);
            else
                SetSpine(asset, 0, 0, Vector2.zero);
        }

        public void SetSpine(SkeletonDataAsset asset, int width, int height, Vector2 anchor)
        {
            SetSpine(asset, width, height, anchor, cloneMaterial: true);
        }

        public void SetSpine(SkeletonDataAsset asset, int width, int height, Vector2 anchor, bool cloneMaterial)
        {
            if (_spineAnimation != null)
                FreeSpine();

            GameObject go = new(asset.Name ?? "SpineSkeleton");
            _spineAnimation = go.AddComponent<SkeletonAnimation>();
            _spineAnimation.SkeletonDataAsset = asset;
            _spineAnimation.Initialize(overwrite: true);

            float scaleInv = asset.Scale > 0f ? 1f / asset.Scale : 1f;
            go.Transform.LocalScale = new Float3(scaleInv, scaleInv, 1f);
            go.Transform.LocalPosition = new Float3(anchor.x, -anchor.y, 0f);

            SetWrapTarget(go, cloneMaterial, width, height);

            if (_spineAnimation.Skeleton != null)
            {
                _spineAnimation.Skeleton.R = _color.r;
                _spineAnimation.Skeleton.G = _color.g;
                _spineAnimation.Skeleton.B = _color.b;
            }

            OnChangeSpine(null);
        }

        protected void LoadSpine()
        {
            if (_contentItem?.skeletonAsset is SkeletonDataAsset asset)
                SetSpine(asset, _contentItem.width, _contentItem.height, _contentItem.skeletonAnchor);
        }

        protected void OnChangeSpine(string? propertyName)
        {
            if (_spineAnimation?.Skeleton == null)
                return;

            if (propertyName == "color")
            {
                _spineAnimation.Skeleton.R = _color.r;
                _spineAnimation.Skeleton.G = _color.g;
                _spineAnimation.Skeleton.B = _color.b;
                return;
            }

            SkeletonData skeletonData = _spineAnimation.Skeleton.Data;
            AnimationState? state = _spineAnimation.AnimationState;
            if (state != null)
            {
                global::Spine.Animation? anim = !string.IsNullOrEmpty(_animationName)
                    ? skeletonData.FindAnimation(_animationName)
                    : null;
                if (anim != null)
                {
                    TrackEntry? trackEntry = state.GetCurrent(0);
                    if (trackEntry == null || trackEntry.Animation.Name != _animationName || (trackEntry.IsComplete && !trackEntry.Loop))
                        trackEntry = state.SetAnimation(0, anim, _loop);
                    else
                        trackEntry.Loop = _loop;

                    if (_playing)
                    {
                        trackEntry.TimeScale = 1f;
                    }
                    else
                    {
                        trackEntry.TimeScale = 0f;
                        trackEntry.TrackTime = Mathf.Lerp(0f, trackEntry.AnimationEnd - trackEntry.AnimationStart, _frame / 100f);
                    }
                }
                else
                {
                    state.ClearTrack(0);
                }
            }

            Skin? skin = !string.IsNullOrEmpty(skinName)
                ? skeletonData.FindSkin(skinName)
                : skeletonData.DefaultSkin;
            if (skin == null && skeletonData.Skins.Count > 0)
                skin = skeletonData.Skins.Items[0];
            if (skin != null && _spineAnimation.Skeleton.Skin != skin)
            {
                _spineAnimation.Skeleton.SetSkin(skin);
                _spineAnimation.Skeleton.SetupPoseSlots();
            }
        }

        protected void FreeSpine()
        {
            if (_spineAnimation != null)
            {
                if (CustomSpineDestroyMethod != null)
                {
                    CustomSpineDestroyMethod(_spineAnimation);
                }
                else if (!_spineAnimation.GameObject.IsDisposed)
                {
                    _spineAnimation.GameObject.Dispose();
                }
                _spineAnimation = null;
            }
        }

        protected void OnUpdateSpine(UpdateContext context)
        {
            if (_spineAnimation?.Skeleton != null)
                _spineAnimation.Skeleton.A = context.alpha * _content.alpha;
        }
    }
}

#endif
