#ifndef CONTOUR_PLANES_INCLUDED
#define CONTOUR_PLANES_INCLUDED

// Cutting planes for the graph surface, published once a frame from
// PlaneCutHighlight.LateUpdate with Shader.SetGlobalVectorArray / SetGlobalFloat.
//
// Declared at file scope, OUTSIDE any CBUFFER: these are true globals. Putting them in
// UnityPerMaterial would break SRP Batcher compatibility, and declaring them on the graph's
// blackboard instead would make the MATERIAL's copy win over Shader.SetGlobal* -- silently.
#define CONTOUR_MAX_PLANES 4

float4 _ContourPlaneEq[CONTOUR_MAX_PLANES];  // xyz = unit world normal, w = -dot(n, centre)
float4 _ContourPlaneO [CONTOUR_MAX_PLANES];  // xyz = quad centre, world space
float4 _ContourPlaneU [CONTOUR_MAX_PLANES];  // xyz = world half-extent vector, quad local +X
float4 _ContourPlaneV [CONTOUR_MAX_PLANES];  // xyz = world half-extent vector, quad local +Z
float4 _ContourBandColor;
float  _ContourPlaneCount;                   // float, not int: SetGlobalFloat works on every
                                             // Unity version; SetGlobalInt does not set an int
float  _ContourBandWidth;                    // full width of the band, world metres
float  _ContourClampToQuad;                  // 1 = only inside the visible quad, 0 = whole level set

// Band         0..1 coverage of the highlight at this fragment.
// BandColor    the highlight colour. It comes out of here rather than off the graph's blackboard
//              because a material property of the same name would shadow the global, silently.
// BandEmission BandColor * Band, ready to go straight into the Emission block. The multiply lives
//              here instead of in a Multiply node so the graph carries one fewer node.
void ContourPlanes_float(float3 PositionWS, out float Band, out float3 BandColor, out float3 BandEmission)
{
    Band      = 0;
    BandColor = _ContourBandColor.rgb;

    int count = (int)_ContourPlaneCount;

    for (int i = 0; i < CONTOUR_MAX_PLANES; i++)
    {
        // Uniform bound, so the loop is uniform across the quad and the derivatives fwidth()
        // needs below stay well defined.
        if (i >= count) break;

        float d = dot(float4(PositionWS, 1.0), _ContourPlaneEq[i]);

        // A fixed world width is sub-pixel where the surface is steep against the plane and a
        // fat stripe where it is grazing. Never let the band be thinner than ~1.5 pixels of
        // gradient, or it dashes and crawls.
        float w   = max(_ContourBandWidth, fwidth(d) * 1.5);
        float hit = 1.0 - smoothstep(w * 0.5, w, abs(d));

        // The maths plane is infinite; the quad the user can see is 1 m across. Project onto the
        // quad's own half-extent vectors -- |dot(rel,U)| <= dot(U,U) is the same test as
        // |rel projected onto U, in units of U| <= 1, with no normalize and no matrix.
        float3 rel = PositionWS - _ContourPlaneO[i].xyz;
        float3 U   = _ContourPlaneU[i].xyz;
        float3 V   = _ContourPlaneV[i].xyz;
        float  insideU = step(abs(dot(rel, U)), dot(U, U));
        float  insideV = step(abs(dot(rel, V)), dot(V, V));
        float  inside  = lerp(1.0, insideU * insideV, _ContourClampToQuad);

        Band = max(Band, hit * inside);
    }

    BandEmission = BandColor * Band;
}

#endif
