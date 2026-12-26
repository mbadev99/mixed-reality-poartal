using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Unity.XR.PXR;
using Unity.XR.OpenXR.Features.PICOSupport;
using UnityEngine;
using UnityEngine.XR;

public sealed class SpatialCutoutPreview : MonoBehaviour, ICutoutPreviewProvider
{
    readonly Dictionary<Guid, PxrSpatialMeshInfo> blocks = new Dictionary<Guid, PxrSpatialMeshInfo>();
    readonly Dictionary<MeshFilter, Mesh> owned = new Dictionary<MeshFilter, Mesh>();
    XRMeshSubsystem started;
    void OnEnable() => OpenXRExtensions.SpatialMeshDataUpdated += Receive;
    void OnDisable()
    {
        OpenXRExtensions.SpatialMeshDataUpdated -= Receive;
        if (started != null && started.running) started.Stop();
        started = null;
        blocks.Clear();
    }
    void OnDestroy() { foreach (var m in owned.Values) if (m) Destroy(m); }
    void Receive(List<PxrSpatialMeshInfo> updates)
    {
        foreach (var b in updates)
            if (b.state == MeshChangeState.Removed) blocks.Remove(b.uuid);
            else if (b.state != MeshChangeState.Unchanged && b.vertices != null && b.indices != null)
                blocks[b.uuid] = b;
    }
    public void BeginPreview(SelectableCutout target, Action<Action,Action> ready,
        Action<string> failed, CancellationToken token)
    {
        if (!isActiveAndEnabled) { failed("Spatial provider disabled"); return; }
        StartCoroutine(Scan(target, ready, failed, token));
    }
    IEnumerator Scan(SelectableCutout target, Action<Action,Action> ready,
        Action<string> failed, CancellationToken token)
    {
        var systems = new List<XRMeshSubsystem>();
        SubsystemManager.GetSubsystems(systems);
        if (systems.Count != 1) { failed("Expected one active PICO mesh subsystem."); yield break; }
        var system = systems[0];
        if (!system.running)
        {
            int permission = 0;
            PXR_PermissionRequest.RequestUserPermissionMR(_ => permission = -1,
                _ => permission = 1, _ => permission = -1);
            while (permission == 0 && !token.IsCancellationRequested) yield return null;
            if (token.IsCancellationRequested) yield break;
            if (permission < 0) { failed("Spatial data permission denied."); yield break; }
            system.Start();
            started = system;
        }
        float until = Time.realtimeSinceStartup + 6f;
        while (blocks.Count == 0 && Time.realtimeSinceStartup < until && !token.IsCancellationRequested)
            yield return null;
        if (token.IsCancellationRequested) yield break;
        if (!target || blocks.Count == 0) { failed("No spatial surfaces received."); yield break; }
        try
        {
            var filter = target.GetComponent<MeshFilter>();
            if (!filter || !filter.sharedMesh) { failed("Missing portal mesh."); yield break; }
            Mesh proposal = Extract(target);
            if (!proposal) { failed("No isolated central surface. Center the cutout on the object."); yield break; }
            Mesh original = filter.sharedMesh;
            bool accepted = false;
            filter.sharedMesh = proposal;
            ready(() => {
                if (!filter || filter.sharedMesh != proposal) throw new InvalidOperationException("Cutout changed.");
                if (owned.TryGetValue(filter, out var previous) && previous) Destroy(previous);
                owned[filter] = proposal;
                accepted = true;
            }, () => {
                if (accepted) return;
                if (filter && filter.sharedMesh == proposal) filter.sharedMesh = original;
                Destroy(proposal);
            });
        }
        catch (Exception e) { failed(e.Message); }
    }

    // Group physical triangles by shared edges in tracking space. Exclude support planes.
    Mesh Extract(SelectableCutout target)
    {
        bool volume = target.VolumeTool != null;
        var tr = target.transform;
        var size = tr.lossyScale;
        float limit = volume ? .5f : .10f / Mathf.Max(.001f, Mathf.Abs(size.z));
        var vertices = new List<Vector3>();
        var graph = new List<List<int>>();
        var ids = new Dictionary<Vector3Int,int>();
        int Id(Vector3 world)
        {
            var k = Vector3Int.RoundToInt(world * 500f);
            if (!ids.TryGetValue(k, out int id)) ids.Add(k, id = ids.Count);
            return id;
        }
        var edges = new Dictionary<(int,int),int>();
        void Link(int a,int b,int face)
        {
            var key = a < b ? (a,b) : (b,a);
            if (edges.TryGetValue(key,out int other))
            { graph[other].Add(face); graph[face].Add(other); }
            else edges[key] = face;
        }
        bool Inside(Vector3 p) => Mathf.Abs(p.x)<=.5f && Mathf.Abs(p.y)<=.5f && Mathf.Abs(p.z)<=limit;
        float best = .28f * .28f;
        int seed = -1;
        foreach (var block in blocks.Values)
        {
            var toWorld = Matrix4x4.TRS(block.position,block.rotation,Vector3.one);
            var local = tr.worldToLocalMatrix * toWorld;
            var v = block.vertices;
            var t = block.indices;
            for (int i=0;i+2<t.Length;i+=3)
            {
                var a = local.MultiplyPoint3x4(v[t[i]]);
                if (!Inside(a)) continue;
                var b = local.MultiplyPoint3x4(v[t[i+1]]);
                var c = local.MultiplyPoint3x4(v[t[i+2]]);
                if (!Inside(b) || !Inside(c)) continue;
                var normal = Vector3.Cross(tr.TransformVector(b-a),tr.TransformVector(c-a)).normalized;
                if (normal.sqrMagnitude < .5f) continue;
                if (volume ? Mathf.Abs(normal.y) > .94f : Mathf.Abs(Vector3.Dot(normal,tr.forward)) < .65f) continue;
                int face = graph.Count;
                graph.Add(new List<int>());
                int x=Id(tr.TransformPoint(a)),y=Id(tr.TransformPoint(b)),z=Id(tr.TransformPoint(c));
                Link(x,y,face); Link(y,z,face); Link(z,x,face);
                var center=(a+b+c)/3f;
                float score=center.x*center.x+center.y*center.y+(volume ? center.z*center.z*.15f : 0f);
                if (score<best) { best=score; seed=face; }
                if (!volume) a.z=b.z=c.z=0;
                vertices.Add(a); vertices.Add(b); vertices.Add(c);
            }
        }
        if (seed<0) return null;
        var seen=new HashSet<int>{seed};
        var queue=new Queue<int>();
        queue.Enqueue(seed);
        var points=new List<Vector3>();
        var indices=new List<int>();
        var bounds=new Bounds(vertices[seed*3],Vector3.zero);
        while(queue.Count>0)
        {
            int f=queue.Dequeue();
            foreach(int n in graph[f]) if(seen.Add(n)) queue.Enqueue(n);
            int k=points.Count;
            for(int j=0;j<3;j++) { var p=vertices[3*f+j]; points.Add(p); bounds.Encapsulate(p); }
            indices.Add(k); indices.Add(k+1); indices.Add(k+2);
            indices.Add(k+2); indices.Add(k+1); indices.Add(k);
        }
        if(points.Count<12 || points.Count>65000 || bounds.size.x*bounds.size.y>.92f) return null;
        var mesh=new Mesh { name="PoARtal Spatial Preview" };
        mesh.SetVertices(points); mesh.SetTriangles(indices,0); mesh.RecalculateNormals();
        return mesh;
    }
}
