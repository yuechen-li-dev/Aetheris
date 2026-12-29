using Aetheris.Interop;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Connectors;

internal static partial class SolidWorks
{
    // Use construction geometry owned by the part. Imported topology, cylindrical faces
    // and translated feature names need not identify the authored joint axis.
    static string SketchName(int index, bool parent) => $"Aetheris_{index}_{(parent ? "Base" : "Follower")}";

    static void CreateJointFrames(Session app, object model, AssemblyRequest job, int definition)
    {
        var manager = app.Invoke("IModelDoc2", model, "get_SketchManager");
        var uses = job.Definitions[^1].Children;
        for (int i = 0; i < job.Joints!.Length; i++)
        {
            var joint = job.Joints[i];
            if (joint.Kind == "Fixed") continue;
            foreach (var use in uses.Where(u => u.Definition == definition && (joint.Parent == u.Name || joint.Child == u.Name)))
            {
                var frame = (Transform3D.FromRowMajor(joint.Frame) * Transform3D.FromRowMajor(use.Local).Inverse()).ToRowMajor();
                app.Invoke("IModelDoc2", model, "ClearSelection2", true);
                app.Invoke("ISketchManager",manager,"Insert3DSketch",true);
                var sketch = app.Invoke("ISketchManager",manager,"get_ActiveSketch");
                Line(8);
                if (joint.Kind == "Prismatic") Line(0);
                bool driver = job.Joints.Any(x => x.Ratio?.Driver == joint.Name);
                if (driver) Line(joint.Parent == use.Name ? 4 : 0);
                app.Invoke("ISketchManager",manager,"Insert3DSketch",true);
                app.Invoke("IFeature",sketch,"set_Name",SketchName(i, joint.Parent == use.Name));
                if (driver || joint.Child == use.Name && joint.Ratio?.Mesh.Internal == false)
                {
                    var line = ((object[])app.Invoke("ISketch",sketch,"GetSketchSegments"))[0];
                    if (!(bool)app.Invoke("ISketchSegment",line,"Select4",false,null) ||
                        !(bool)app.Invoke("IModelDoc2",model,"InsertAxis2",true))
                        throw new InvalidDataException($"Cannot construct shaft reference for {joint.Name}.");
                    var shaft = app.Invoke("IModelDoc2",model,"FeatureByPositionReverse",0);
                    app.Invoke("IFeature",shaft,"set_Name",$"Shaft_{i}");
                    if ((bool)app.Invoke("IFeature",shaft,"Select2",false,0))
                        app.Invoke("IModelDoc2",model,"BlankRefGeom");
                }
                if ((bool)app.Invoke("IFeature",sketch,"Select2",false,0))
                    app.Invoke("IModelDoc2", model, "BlankSketch");

                void Line(int axis)
                {
                    object?[] xyz = Enumerable.Range(0,6).Select(n => (object)
                        ((frame[12+n%3] + (n >= 3 ? 10*frame[axis+n%3] : 0))/1000)).ToArray();
                    if (app.Invoke("ISketchManager",manager,"CreateLine",xyz) == null)
                        throw new InvalidDataException($"Cannot create {joint.Name} axis on {use.Name}.");
                }
            }
        }
    }

    static void Constrain(Session app, object model, Usage[] uses, object[] added, ExchangeJoint[] joints)
    {
        var components = uses.Select((u,i) => (u.Name, c: added[i])).ToDictionary(p => p.Name, p => p.c);
        void Clear() => app.Invoke("IModelDoc2",model,"ClearSelection2",true);
        void Select(object c, bool append)
        {
            if (!(bool)app.Invoke("IComponent2",c,"Select4",append,null,false))
                throw new InvalidDataException("Could not select a joint component.");
        }
        foreach (var (name,c) in components)
        {
            app.Invoke("IComponent2",c,"set_ComponentReference",name);
            bool ground = !joints.Any(j => j.Child == name);
            if ((bool)app.Invoke("IComponent2",c,"IsFixed") == ground) continue;
            Clear();
            Select(c,false);
            app.Invoke("IAssemblyDoc",model,ground ? "FixComponent" : "UnfixComponent");
        }
        for (int i = 0; i < joints.Length; i++)
        {
            var j = joints[i];
            var a = components[j.Parent];
            var b = components[j.Child];
            Clear();
            if (j.Kind == "Fixed")
            {
                Select(a,false);
                Select(b,true);
                Mate(16,"Lock");
                continue;
            }
            bool hinge = j.Kind == "Revolute";
            // The other mates already enforce parallel axes. Point on line removes
            // the two remaining transverse translations without a redundant plane.
            Pick(a,true,0,hinge || j.Kind == "Wrist");
            Pick(b,false,0,hinge);
            Mate(0,hinge ? "Pivot" : "Guide");
            if (j.Kind == "Wrist") continue;
            Clear();
            Pick(a,true,hinge ? 0 : 1,false);
            Pick(b,false,hinge ? 0 : 1,false);
            Mate(3,"Parallel");

            void Pick(object c, bool parent, int index, bool point)
            {
                var feature = app.Invoke("IComponent2",c,"FeatureByName",SketchName(i,parent))
                    ?? throw new InvalidDataException($"Missing {j.Name} axis on {(parent ? j.Parent : j.Child)}.");
                var sketch = app.Invoke("IFeature",feature,"GetSpecificFeature2");
                var line = ((object[])app.Invoke("ISketch",sketch,"GetSketchSegments"))[index];
                var entity = point ? app.Invoke("ISketchLine",line,"GetStartPoint2") : line;
                if (!(bool)app.Invoke(point ? "ISketchPoint" : "ISketchSegment",entity,"Select4",!parent,null))
                    throw new InvalidDataException($"Cannot select {j.Name} reference.");
            }
            void Mate(int type, string label)
            {
                object?[] args = [type,2,false,0d,0d,0d,0d,0d,0d,0d,0d,false,false,0,0];
                var mate = app.Invoke("IAssemblyDoc",model,"AddMate5",args);
                if (mate == null || (int)args[^1]! != 1)
                    throw new InvalidDataException($"{j.Name} {label} mate error {args[^1]}.");
                app.Invoke("IFeature",mate,"set_Name",$"Aetheris_{i}_{label}_{j.Name}");
            }
        }
        for (int i = 0; i < joints.Length; i++)
        {
            if (joints[i].Ratio is not { } ratio) continue;
            Clear();
            void Axis(int k, bool append, bool parent = false)
            {
                var shaft = app.Invoke("IComponent2",components[parent ? joints[k].Parent : joints[k].Child],"FeatureByName",$"Shaft_{k}")
                    ?? throw new InvalidDataException($"Missing shaft for {joints[k].Name}.");
                var type = app.Invoke("IFeature",shaft,"GetTypeName2");
                if (type is not "RefAxis" || !(bool)app.Invoke("IFeature",shaft,"Select2",append,1))
                    throw new InvalidDataException($"Cannot select {type} for {joints[k].Name}.");
            }
            // SOLIDWORKS solves rolling relative to the line of centres.
            // Use the two physical gears, never a coaxial sun/carrier pair.
            var mesh = ratio.Mesh;
            Axis(Array.FindIndex(joints, j => j.Name == ratio.Driver),false,mesh.Internal);
            Axis(Array.FindIndex(joints, j => j.Child == mesh.Second),true);
            object?[] args = [10,mesh.Internal ? 1 : 0,false,0d,0d,0d,
                (double)mesh.FirstTeeth,(double)mesh.SecondTeeth,0d,0d,0d,false,false,0,0];
            var gear = app.Invoke("IAssemblyDoc",model,"AddMate5",args);
            if (gear == null || (int)args[^1]! != 1)
                throw new InvalidDataException($"Cannot mesh {mesh.First} with {mesh.Second}: gear mate error {args[^1]}.");
            app.Invoke("IFeature",gear,"set_Name",$"Aetheris_{i}_Ratio_{joints[i].Name}");
        }
        Clear();
        app.Invoke("IModelDoc2",model,"ForceRebuild3",false);
    }

    static JointEvidence[] Drive(Session app, object model, Usage[] uses, ExchangeJoint[] joints)
    {
        var components = ((object[])app.Invoke("IAssemblyDoc",model,"GetComponents",true))
            .ToDictionary(c => (string)app.Invoke("IComponent2",c,"get_ComponentReference"));
        var math = app.Call("GetMathUtility");
        var evidence = new List<JointEvidence>();
        foreach (var use in uses)
            if ((bool)app.Invoke("IComponent2",components[use.Name],"IsFixed") != !joints.Any(j => j.Child == use.Name))
                throw new InvalidDataException($"Grounding changed for {use.Name}.");
        for (int i = 0; i < joints.Length; i++)
        {
            var j = joints[i];
            if (j.Kind == "Fixed") Check("Lock",16);
            else
            {
                Check(j.Kind == "Revolute" ? "Pivot" : "Guide",0);
                if (j.Kind != "Wrist") Check("Parallel",3);
                if (j.Ratio != null) Check("Ratio",10);
            }
            Dictionary<string,double[]>? observed = null;
            if (j.Expected != null)
            {
                bool coupled = joints.Any(x => x.Ratio?.Driver == j.Name);
                if (coupled) DriveGear();
                else Move(j.Expected[j.Child]);
                observed = components.ToDictionary(k => k.Key, k => FromSw((double[])app.Invoke("IMathTransform",
                    app.Invoke("IComponent2",k.Value,"get_Transform2"),"get_ArrayData")));
                if (!coupled) Move(uses.Single(u => u.Name == j.Child).Local);
            }
            evidence.Add(new(j.Name,j.Kind,observed));

            void Check(string label,int type)
            {
                var f = app.Invoke("IAssemblyDoc",model,"FeatureByName",$"Aetheris_{i}_{label}_{j.Name}");
                if (f == null || (bool)app.Invoke("IFeature",f,"IsSuppressed") ||
                    (int)app.Invoke("IFeature",f,"GetErrorCode2",false) != 0 ||
                    (int)app.Invoke("IMate2",app.Invoke("IFeature",f,"GetSpecificFeature2"),"get_Type") != type)
                    throw new InvalidDataException($"Missing or invalid reopened {j.Name} {label} mate.");
            }
            void DriveGear()
            {
                // A component transform can bypass gear mates. Drive the shaft with
                // a temporary angle constraint in the read-only verification copy.
                // The two transverse sketch lines start perpendicular.
                foreach (bool parent in new[] { true, false })
                {
                    var component = components[parent ? j.Parent : j.Child];
                    var feature = app.Invoke("IComponent2",component,"FeatureByName",SketchName(i,parent));
                    var sketch = app.Invoke("IFeature",feature,"GetSpecificFeature2");
                    var line = ((object[])app.Invoke("ISketch",sketch,"GetSketchSegments"))[1];
                    if (!(bool)app.Invoke("ISketchSegment",line,"Select4",!parent,null))
                        throw new InvalidDataException($"Cannot select the {j.Name} drive reference.");
                }
                object?[] args = [6,2,false,0d,0d,0d,0d,0d,(90-j.Delta)*Math.PI/180,0d,0d,false,false,0,0];
                var angle = app.Invoke("IAssemblyDoc",model,"AddMate5",args);
                if (angle == null || (int)args[^1]! != 1)
                    throw new InvalidDataException($"Cannot drive {j.Name} by {j.Delta} degrees: angle mate error {args[^1]}.");
                app.Invoke("IModelDoc2",model,"ForceRebuild3",false);
            }
            void Move(double[] target)
            {
                // The drag solver can advance only partway in a closed chain.
                // Reapply only the driver, never pose its followers for it.
                var c = components[j.Child];
                double residual = double.PositiveInfinity;
                for (int pass = 0; pass < 24; pass++)
                {
                    var transform = app.Invoke("IMathUtility",math,"CreateTransform",ToSw(target));
                    if (!(bool)app.Invoke("IComponent2",c,"SetTransformAndSolve2",transform))
                        throw new InvalidDataException($"SOLIDWORKS could not drive {j.Name}.");
                    var actual = FromSw((double[])app.Invoke("IMathTransform",
                        app.Invoke("IComponent2",c,"get_Transform2"),"get_ArrayData"));
                    var error = target.Zip(actual, (a,b) => Math.Abs(a-b)).Max();
                    // Keep the exchange rotation threshold. Qualification also
                    // measures the translation and rotation of every follower.
                    if (error <= 1e-8) return;
                    if (error >= residual) break;
                    residual = error;
                }
                throw new InvalidDataException($"{j.Name} did not reach the requested transform (residual {residual:G6}).");
            }
        }
        return evidence.ToArray();
    }
}
