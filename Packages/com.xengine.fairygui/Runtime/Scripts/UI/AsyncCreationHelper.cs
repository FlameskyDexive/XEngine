// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;
using System.Threading;

using FairyGUI.Utils;

using XEngine.Async;

namespace FairyGUI
{
    /// <summary>
    /// Time-sliced asynchronous UI object construction driven by XEngine's zero-allocation
    /// <see cref="XTask"/> frame loop.
    /// </summary>
    public static class AsyncCreationHelper
    {
        public static void CreateObject(PackageItem item, UIPackage.CreateObjectCallback callback)
        {
            CreateObjectFireAndForget(item, callback).Forget();
        }

        private static async XTaskVoid CreateObjectFireAndForget(PackageItem item, UIPackage.CreateObjectCallback callback)
        {
            GObject? result = await CreateObjectAsync(item);
            callback?.Invoke(result);
        }

        public static async XTask<GObject?> CreateObjectAsync(PackageItem item, CancellationToken cancellationToken = default)
        {
            Stats.LatestObjectCreation = 0;
            Stats.LatestGraphicsCreation = 0;

            float frameTime = UIConfig.frameTimeForAsyncUIConstruction;

            List<DisplayListItem> itemList = new List<DisplayListItem>();
            DisplayListItem di = new DisplayListItem(item, ObjectType.Component);
            di.childCount = CollectComponentChildren(item, itemList);
            itemList.Add(di);

            int cnt = itemList.Count;
            List<GObject> objectPool = new List<GObject>(cnt);
            float t = FairyTime.realtimeSinceStartup;
            bool alreadyNextFrame = false;

            for (int i = 0; i < cnt; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                di = itemList[i];
                if (di.packageItem != null)
                {
                    GObject? obj = UIObjectFactory.NewObject(di.packageItem);
                    if (obj != null)
                    {
                        objectPool.Add(obj);
                        UIPackage._constructing++;
                        try
                        {
                            if (di.packageItem.type == PackageItemType.Component)
                            {
                                int poolStart = objectPool.Count - di.childCount - 1;
                                ((GComponent)obj).ConstructFromResource(objectPool, poolStart);
                                objectPool.RemoveRange(poolStart, di.childCount);
                            }
                            else
                            {
                                obj.ConstructFromResource();
                            }
                        }
                        finally
                        {
                            UIPackage._constructing--;
                        }
                    }
                }
                else
                {
                    GObject? obj = UIObjectFactory.NewObject(di.type);
                    if (obj != null)
                    {
                        objectPool.Add(obj);
                        if (di.type == ObjectType.List && di.listItemCount > 0)
                        {
                            int poolStart = objectPool.Count - di.listItemCount - 1;
                            for (int k = 0; k < di.listItemCount; k++)
                                ((GList)obj).itemPool.ReturnObject(objectPool[k + poolStart]);
                            objectPool.RemoveRange(poolStart, di.listItemCount);
                        }
                    }
                }

                if ((i % 5 == 0) && FairyTime.realtimeSinceStartup - t >= frameTime)
                {
                    await XTask.NextFrame(FrameTiming.Update, cancellationToken);
                    t = FairyTime.realtimeSinceStartup;
                    alreadyNextFrame = true;
                }
            }

            if (!alreadyNextFrame)
                await XTask.NextFrame(FrameTiming.Update, cancellationToken);

            return objectPool.Count > 0 ? objectPool[0] : null;
        }

        private static int CollectComponentChildren(PackageItem item, List<DisplayListItem> list)
        {
            ByteBuffer? buffer = item.rawData;
            if (buffer == null)
                return 0;

            buffer.Seek(0, 2);

            int dcnt = buffer.ReadShort();
            for (int i = 0; i < dcnt; i++)
            {
                int dataLen = buffer.ReadShort();
                int curPos = buffer.position;

                buffer.Seek(curPos, 0);

                ObjectType type = (ObjectType)buffer.ReadByte();
                string? src = buffer.ReadS();
                string? pkgId = buffer.ReadS();

                buffer.position = curPos;

                DisplayListItem di;
                if (src != null)
                {
                    UIPackage? pkg = pkgId != null ? UIPackage.GetById(pkgId) : item.owner;
                    PackageItem? pi = pkg?.GetItem(src);
                    di = new DisplayListItem(pi, type);

                    if (pi != null && pi.type == PackageItemType.Component)
                        di.childCount = CollectComponentChildren(pi, list);
                }
                else
                {
                    di = new DisplayListItem(null, type);
                    if (type == ObjectType.List)
                        di.listItemCount = CollectListChildren(buffer, list);
                }

                list.Add(di);
                buffer.position = curPos + dataLen;
            }

            return dcnt;
        }

        private static int CollectListChildren(ByteBuffer buffer, List<DisplayListItem> list)
        {
            buffer.Seek(buffer.position, 8);

            string? defaultItem = buffer.ReadS();
            int listItemCount = 0;
            int itemCount = buffer.ReadShort();
            for (int i = 0; i < itemCount; i++)
            {
                int nextPos = buffer.ReadShort();
                nextPos += buffer.position;

                string? url = buffer.ReadS() ?? defaultItem;
                if (!string.IsNullOrEmpty(url))
                {
                    PackageItem? pi = UIPackage.GetItemByURL(url);
                    if (pi != null)
                    {
                        DisplayListItem di = new DisplayListItem(pi, pi.objectType);
                        if (pi.type == PackageItemType.Component)
                            di.childCount = CollectComponentChildren(pi, list);

                        list.Add(di);
                        listItemCount++;
                    }
                }
                buffer.position = nextPos;
            }

            return listItemCount;
        }

        private sealed class DisplayListItem
        {
            public readonly PackageItem? packageItem;
            public readonly ObjectType type;
            public int childCount;
            public int listItemCount;

            public DisplayListItem(PackageItem? pi, ObjectType type)
            {
                packageItem = pi;
                this.type = type;
            }
        }
    }
}
