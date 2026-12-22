// This file is part of the FairyGUI package for the XEngine Game Engine.
// Licensed under the MIT License. See the LICENSE file in the project root for details.
// Ported from FairyGUI-unity (MIT License).

using System;
using System.Collections.Generic;

using XEngine.Runtime;

namespace FairyGUI
{
    public static class UIObjectFactory
    {
        public delegate GComponent GComponentCreator();
        public delegate GLoader GLoaderCreator();

        private static readonly Dictionary<string, GComponentCreator> packageItemExtensions = new();
        private static GLoaderCreator? loaderCreator;

        // Optional hook populated by Node 7 for ObjectType.Loader3D.
        internal static Func<GObject>? CreateLoader3DFactory;

        public static void SetPackageItemExtension(string url, Type type)
        {
            SetPackageItemExtension(url, () => (GComponent)Activator.CreateInstance(type)!);
        }

        public static void SetPackageItemExtension(string url, GComponentCreator creator)
        {
            if (url == null)
                throw new Exception("Invalid url: null");

            PackageItem? pi = UIPackage.GetItemByURL(url);
            if (pi != null)
                pi.extensionCreator = creator;

            packageItemExtensions[url] = creator;
        }

        public static void SetLoaderExtension(Type type)
        {
            loaderCreator = () => (GLoader)Activator.CreateInstance(type)!;
        }

        public static void SetLoaderExtension(GLoaderCreator creator)
        {
            loaderCreator = creator;
        }

        internal static void ResolvePackageItemExtension(PackageItem pi)
        {
            if (!packageItemExtensions.TryGetValue(UIPackage.URL_PREFIX + pi.owner.id + pi.id, out pi.extensionCreator)
                && !packageItemExtensions.TryGetValue(UIPackage.URL_PREFIX + pi.owner.name + "/" + pi.name, out pi.extensionCreator))
            {
                pi.extensionCreator = null;
            }
        }

        [OnAssemblyUnload]
        public static void Clear()
        {
            packageItemExtensions.Clear();
            loaderCreator = null;
        }

        public static GObject? NewObject(PackageItem pi, Type? userClass = null)
        {
            GObject? obj;
            if (pi.type == PackageItemType.Component)
            {
                if (userClass != null)
                {
                    Stats.LatestObjectCreation++;
                    obj = (GComponent)Activator.CreateInstance(userClass)!;
                }
                else if (pi.extensionCreator != null)
                {
                    Stats.LatestObjectCreation++;
                    obj = pi.extensionCreator();
                }
                else
                {
                    obj = NewObject(pi.objectType);
                }
            }
            else
            {
                obj = NewObject(pi.objectType);
            }

            if (obj != null)
                obj.packageItem = pi;

            return obj;
        }

        public static GObject? NewObject(ObjectType type)
        {
            Stats.LatestObjectCreation++;

            return type switch
            {
                ObjectType.Image => new GImage(),
                ObjectType.MovieClip => new GMovieClip(),
                ObjectType.Component => new GComponent(),
                ObjectType.Text => new GTextField(),
                ObjectType.RichText => new GRichTextField(),
                ObjectType.InputText => new GTextInput(),
                ObjectType.Group => new GGroup(),
                ObjectType.List => new GList(),
                ObjectType.Graph => new GGraph(),
                ObjectType.Loader => loaderCreator != null ? loaderCreator() : new GLoader(),
                ObjectType.Button => new GButton(),
                ObjectType.Label => new GLabel(),
                ObjectType.ProgressBar => new GProgressBar(),
                ObjectType.Slider => new GSlider(),
                ObjectType.ScrollBar => new GScrollBar(),
                ObjectType.ComboBox => new GComboBox(),
                ObjectType.Tree => new GTree(),
                ObjectType.Loader3D => CreateLoader3DFactory != null ? CreateLoader3DFactory() : new GLoader3D(),
                _ => null,
            };
        }
    }
}
