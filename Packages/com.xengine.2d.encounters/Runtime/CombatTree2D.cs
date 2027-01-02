// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;

using XEngine.Vector;
using XEngine.NodePlay;
using XEngine.NodePlay.BT;
using XEngine.NodePlay.Tasks;

namespace XEngine.Runtime;

/// <summary>Editable NodePlay starting points. Higher priority actions can interrupt a running patrol.</summary>
public static class CombatTree2D
{
    public static NPBehaviourTreeAsset Create(Tactic2D tactic, string skill = "Strike", string special = "Nova")
    {
        var tree = new NPBehaviourTreeAsset { Repeat = true };
        var root = tree.AddNode(new BTSelector { Dynamic = true });
        void Link(NPNode parent, NPNode child)
        {
            if (tree.Connect(parent, child, out var error) == null) throw new InvalidOperationException(error);
        }
        void Action(NPNode parent, NPActionTask action) => Link(parent, tree.AddNode(new BTActionNode { Action = action }));
        void Test(NPNode parent, NPConditionTask condition) => Link(parent, tree.AddNode(new BTConditionNode { Condition = condition }));
        void Attack(string key)
        {
            var branch = tree.AddNode(new BTSequencer());
            Link(root, branch);
            Test(branch, new FindTarget2D());
            Test(branch, new CanUseAbility2D { Skill = new() { InlineValue = key } });
            Action(branch, new FaceTarget2D());
            Action(branch, new UseAbility2D { Skill = new() { InlineValue = key } });
            Action(branch, new WaitForActionEnd2D());
        }
        if (tactic is Tactic2D.Mage or Tactic2D.Boss) Attack(special);
        Attack(skill);
        var move = tree.AddNode(new BTSequencer { Dynamic = true });
        Link(root, move);
        Test(move, new FindTarget2D());
        if (tactic is Tactic2D.Mage or Tactic2D.Archer) Action(move, new KeepDistance2D());
        else Action(move, new MoveToTarget2D());
        if (tactic == Tactic2D.Defender) Action(move, new Block2D());
        if (tactic == Tactic2D.Charger) Action(move, new Dodge2D());
        Action(root, new Patrol2D());
        return tree;
    }
}
