using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Interface.Textures.TextureWraps;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace BetterDeaths.Windows;

// Plain game-created nodes only. No custom vtables, addon windows, input callbacks or finalizers.
internal sealed unsafe class GcdHudImage : IDisposable
{
    private readonly AtkUnitBase* host;
    private AtkImageNode* image;
    private AtkCollisionNode* hit;
    private ImageParts* parts;
    private nint textureHandle;
    private (Vector2 Local, Vector2 Scale, Vector2 Size, bool Editable)? lastLayout;
    private struct ImageParts { public AtkUldPartsList List; public AtkUldPart Part; public AtkUldAsset Asset; }

    internal GcdHudImage(AtkUnitBase* host)
    {
        this.host = host;
        try
        {
            image = AtkUldManager.CreateAtkImageNode();
            hit = AtkUldManager.CreateAtkCollisionNode();
            parts = (ImageParts*)NativeMemory.AllocZeroed((nuint)sizeof(ImageParts));
            if (image == null || hit == null || parts == null) throw new OutOfMemoryException();
            parts->Asset.AtkTexture.Ctor();
            parts->List.PartCount = 1;
            parts->List.Parts = &parts->Part;
            parts->Part.UldAsset = &parts->Asset;
            // The native constructors don't load ULD node data for plugin-created nodes.
            image->Type = NodeType.Image;
            image->PartsList = &parts->List;
            image->PartId = 0;
            image->WrapMode = 0;
            image->Flags = 0;
            image->NodeFlags = NodeFlags.Enabled;
            hit->Type = NodeType.Collision;
            // Without EmitsEvents the game omits this node from its frontmost mouse-hit list.
            hit->NodeFlags = NodeFlags.Enabled | NodeFlags.HasCollision | NodeFlags.RespondToMouse | NodeFlags.EmitsEvents;
            hit->CollisionType = CollisionType.Hit;
            hit->Uses = 1;
            hit->LinkedComponent = null;
            Append(host->RootNode, (AtkResNode*)image);
            RefreshLists();
        }
        catch { Dispose(); throw; }
    }

    internal void Show(IDrawListTextureWrap surface, Vector2 pos, Vector2 size, bool editable)
    {
        var parent = image->ParentNode;
        var scale = new Vector2(parent->Transform.M11, parent->Transform.M22);
        if (!(scale.X > 0 && scale.Y > 0)) { Hide(); return; }
        var local = (pos - new Vector2(parent->ScreenX, parent->ScreenY)) / scale;
        var handle = (nint)surface.Handle.Handle;
        if (textureHandle != handle)
        {
            var replacement = (Texture*)Plugin.TextureProvider.ConvertToKernelTexture(surface, leaveWrapOpen: true);
            if (replacement == null) throw new InvalidOperationException("Could not bind the GCD texture.");
            var old = parts->Asset.AtkTexture.KernelTexture;
            parts->Asset.AtkTexture.KernelTexture = replacement;
            parts->Asset.AtkTexture.TextureType = TextureType.KernelTexture;
            if (textureHandle != 0 && old != null) old->DecRef();
            textureHandle = handle;
        }
        var layout = (local, scale, size, editable);
        if (lastLayout == layout) return;
        lastLayout = layout;
        parts->Part.Width = (ushort)Math.Clamp(MathF.Ceiling(size.X), 1, ushort.MaxValue);
        parts->Part.Height = (ushort)Math.Clamp(MathF.Ceiling(size.Y), 1, ushort.MaxValue);
        Layout((AtkResNode*)image, local, scale);
        if (editable) Layout((AtkResNode*)hit, local, scale);
        if (editable != (hit->ParentNode != null))
        {
            if (editable) Append(parent, (AtkResNode*)hit);
            else RemoveHit();
            RefreshLists();
        }
    }

    private void Layout(AtkResNode* node, Vector2 local, Vector2 scale)
    {
        node->SetPositionFloat(local.X, local.Y);
        node->SetScale(1 / scale.X, 1 / scale.Y);
        node->SetWidth(parts->Part.Width);
        node->SetHeight(parts->Part.Height);
        node->ToggleVisibility(true);
    }

    internal bool OwnsHit(Vector2 point)
    {
        var manager = FFXIVClientStructs.FFXIV.Client.UI.RaptureAtkUnitManager.Instance();
        if (hit->ParentNode == null || manager == null || point.X < 0 || point.Y < 0 ||
            point.X > short.MaxValue || point.Y > short.MaxValue) return false;
        AddonCollision result = default;
        manager->GetAddonCollision(&result, (short)point.X, (short)point.Y);
        return GcdHudPlacement.OwnsNativeHit((nint)host, (nint)hit,
            (nint)result.UnitBase, (nint)result.CollisionNode);
    }

    internal void Hide()
    {
        lastLayout = null;
        image->ToggleVisibility(false);
        if (hit->ParentNode == null) return;
        RemoveHit();
        RefreshLists();
    }

    private bool RemoveHit()
    {
        if (hit == null || hit->ParentNode == null) return false;
        // Do not disturb the actual frontmost window or the player's keyboard/controller focus.
        var stage = AtkStage.Instance();
        if (stage != null && stage->AtkCollisionManager != null &&
            stage->AtkCollisionManager->IntersectingCollisionNode == hit)
        {
            stage->AtkCollisionManager->IntersectingCollisionNode = null;
            stage->AtkCollisionManager->IntersectingAddon = null;
        }
        if (host->CursorTarget == (AtkResNode*)hit) host->CursorTarget = null;
        return Unlink((AtkResNode*)hit);
    }

    private void RefreshLists()
    {
        host->UldManager.UpdateDrawNodeList();
        host->UpdateCollisionNodeList(false);
    }

    // Append without changing any original child's order or the host's ULD object IDs.
    private static void Append(AtkResNode* parent, AtkResNode* child)
    {
        var last = parent->ChildNode;
        if (last == null) parent->ChildNode = child;
        else
        {
            while (last->PrevSiblingNode != null) last = last->PrevSiblingNode;
            last->PrevSiblingNode = child;
        }
        child->NextSiblingNode = last;
        child->ParentNode = parent;
        parent->ChildCount++;
    }

    private static bool Unlink(AtkResNode* child)
    {
        if (child == null || child->ParentNode == null) return false;
        var parent = child->ParentNode;
        if (parent->ChildNode == child) parent->ChildNode = child->PrevSiblingNode;
        if (child->NextSiblingNode != null) child->NextSiblingNode->PrevSiblingNode = child->PrevSiblingNode;
        if (child->PrevSiblingNode != null) child->PrevSiblingNode->NextSiblingNode = child->NextSiblingNode;
        parent->ChildCount--;
        child->ParentNode = child->NextSiblingNode = child->PrevSiblingNode = null;
        return true;
    }

    public void Dispose()
    {
        // Remove both from game-owned caches before freeing either node or its texture.
        if (RemoveHit() | Unlink((AtkResNode*)image)) RefreshLists();
        if (hit != null) { hit->Destroy(true); hit = null; }
        if (image != null) { image->PartsList = null; image->Destroy(true); image = null; }
        if (parts == null) return;
        if (textureHandle != 0) parts->Asset.AtkTexture.KernelTexture->DecRef();
        NativeMemory.Free(parts);
        parts = null;
    }
}
