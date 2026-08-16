using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class FunctionRenderer : MonoBehaviour
{
    //when using function from this class, z is the vertical, x is left and right, and y is forward and backward
    //
    //If the string starts with PmSqrtToken the rest of it is a RADICAND, not a height: this renderer
    //builds both z = +sqrt(rest) and z = -sqrt(rest) into one mesh.  The token stays in this field --
    //NetworkLineDrawer.LateSyncOneDrawing replays a late joiner's copy from exactly this string, so
    //stripping it here would give them one sheet instead of two.
    public string function;

    //The graphing keyboard's plus-minus-root key types this in.  Written as escapes so this file
    //stays pure ASCII; the glyphs are U+00B1 and U+221A, which is what the key's own label renders.
    //MenuControl types this constant rather than a second copy of the literal.
    public const string PmSqrtToken = "\u00B1\u221A";

    //the mins and maxs are all points on the function, not in world or local space
    public int xmin;
    public int xmax;
    public int ymin;
    public int ymax;
    public float zmin;
    public float zmax;
    public float zIncrement = .12f;
    public float xStep = .12f;
    public float yStep = .12f;
    public bool scaleZ = true;
    public bool bigBox = false;

    private Mesh mesh;
    private float zCutoff = 10000;


    void Awake()
    {
        mesh = new Mesh();
        GetComponent<MeshFilter>().mesh = mesh;
        GetComponent<MeshRenderer>().material = new Material(GetComponent<MeshRenderer>().material);
    }

    public void SetFunction(string newFunction, int newxmin, int newxmax, int newymin, int newymax, bool newScaleZ, float newZIncrement)
    {
        function = newFunction;
        xmin = newxmin;
        xmax = newxmax;
        ymin = newymin;
        ymax = newymax;
        scaleZ = newScaleZ;
        zIncrement = newZIncrement;
        GenerateGraph();
    }

    public void SetFunction(string newFunction, int newxmin, int newxmax, int newymin, int newymax, bool newScaleZ,  float newXStep, float newYStep, float newZIncrement)
    {
        function = newFunction;
        xmin = newxmin;
        xmax = newxmax;
        ymin = newymin;
        ymax = newymax;
        scaleZ = newScaleZ;
        zIncrement = newZIncrement;
        xStep = newXStep;
        yStep = newYStep;
        GenerateGraph();
    }

    void GenerateGraph()
    {
        if (function == null)
        {
            throw new InvalidOperationException("No function to graph");
        }
        if (xmax <= xmin)
        {
            throw new InvalidOperationException("Invalid x bounds");
        }
        if (ymax <= ymin)
        {
            throw new InvalidOperationException("Invalid y bounds");
        }
        // A leading PmSqrtToken makes the rest of the string a radicand and turns this into a
        // two-sheet surface. It has to be the very first thing: the token anywhere else (including a
        // second one) is rejected rather than guessed at. `expr` is what the evaluator ever sees --
        // FunctionEvaluator has no sqrt of its own and never learns about the token.
        string expr = function;
        bool pmSqrt = false;
        if (expr.StartsWith(PmSqrtToken, StringComparison.Ordinal))
        {
            pmSqrt = true;
            expr = expr.Substring(PmSqrtToken.Length);
            if (expr.Length == 0)
            {
                throw new InvalidOperationException("Put something under the " + PmSqrtToken);
            }
        }
        if (expr.IndexOf(PmSqrtToken, StringComparison.Ordinal) != -1)
        {
            throw new InvalidOperationException(PmSqrtToken + " only works at the very start of the function");
        }

        // Raising this past ~180 would push a two-sheet mesh over Unity's 65535 UInt16 index limit
        // while ordinary graphs still work to ~255. 2 * 101 * 101 = 20402 today.
        int numPoints = 100;
        float xIncrement = (float)(xmax - xmin) / numPoints;
        float yIncrement = (float)(ymax - ymin) / numPoints;
        int rowCount = numPoints + 1;
        int gridCount = rowCount * rowCount;
        int vertexCount = pmSqrt ? gridCount * 2 : gridCount;
        int triangleCount = numPoints * numPoints * 2;
        Vector3[] vertices = new Vector3[vertexCount];
        int currentIndex = 0;

        // Null for an ordinary graph, meaning "every lattice point has a height". For a two-sheet
        // surface it marks the points where the radicand went negative, which carve a hole rather
        // than flattening to z = 0 the way the NaN clamp below does.
        bool[] valid = pmSqrt ? new bool[gridCount] : null;

        float xi = xmin;
        float yi = ymin;
        float zi = 0;

        if (pmSqrt)
        {
            // Seeded from the samples themselves, not from a corner: the corner may well be one of
            // the invalid points. The range is symmetric by construction, which is what lets both
            // sheets share one normalisation and land as mirror images of each other.
            float maxRoot = 0;
            bool anyValid = false;

            for (int i = 0; i < rowCount; i++)
            {
                for (int j = 0; j < rowCount; j++)
                {
                    xi = xmin + i * xIncrement;
                    yi = ymin + j * yIncrement;
                    float radicand = FunctionEvaluator.EvaluateFunction(expr, xi, yi);
                    zi = Mathf.Sqrt(radicand);

                    if (float.IsNaN(radicand) || radicand < 0 || zi > zCutoff)
                    {
                        valid[currentIndex] = false;
                        zi = 0;
                    }
                    else
                    {
                        valid[currentIndex] = true;
                        anyValid = true;
                        if (zi > maxRoot)
                        {
                            maxRoot = zi;
                        }
                    }

                    vertices[currentIndex] = new Vector3(xi, zi, yi);
                    vertices[currentIndex + gridCount] = new Vector3(xi, -zi, yi);
                    currentIndex++;
                }
            }

            if (!anyValid)
            {
                throw new InvalidOperationException("What's under the " + PmSqrtToken + " is negative everywhere in these bounds");
            }

            zmax = maxRoot;
            zmin = -maxRoot;
        }
        else
        {
            zmin = FunctionEvaluator.EvaluateFunction(expr, xi, yi);
            zmax = FunctionEvaluator.EvaluateFunction(expr, xi, yi);
            if (zmin < -zCutoff)
            {
                zmin = -zCutoff;
                zmax = -zCutoff;
            }
            else if (zmin > zCutoff)
            {
                zmin = zCutoff;
                zmax = zCutoff;
            }

            for (int i = 0; i < numPoints+1; i++)
            {
                for (int j = 0; j < numPoints+1; j++)
                {
                    xi = xmin + i * xIncrement;
                    yi = ymin + j*yIncrement;
                    try
                    {
                        zi = FunctionEvaluator.EvaluateFunction(expr, xi, yi);
                        if (float.IsNaN(zi) || Mathf.Abs(zi) > zCutoff)
                        {
                            Debug.Log("Not a number error");
                            zi = 0;
                        }
                        else if (zi > zmax)
                        {
                            zmax = zi;
                        }
                        else if (zi < zmin)
                        {
                            zmin = zi;
                        }

                        vertices[currentIndex++] = new Vector3(xi, zi, yi);
                    }
                    catch (InvalidOperationException e)
                    {
                        throw e;
                    }
                }
            }
        }

        // A constant function has no z range to normalise against. This used to sit inside the
        // vertex loop, where it could only ever fire on the first iteration.
        if (zmax - zmin == 0)
        {
            zmin = zmin - 1;
            zmax = zmax + 1;
        }

        // The gradient bounds are the same for every vertex, so they are written once. They used
        // to be set inside the loop below: 10,201 GetComponent calls and 20,402 SetFloat calls
        // per graph, all storing the same two numbers.
        Material gradient = GetComponent<MeshRenderer>().material;
        if (scaleZ)
        {
            gradient.SetFloat("_TopHeight", bigBox ? .75f : .6f);
            gradient.SetFloat("_BottomHeight", bigBox ? -.75f : -.6f);
        }
        else
        {
            gradient.SetFloat("_TopHeight", zmax * zIncrement);
            gradient.SetFloat("_BottomHeight", zmin * zIncrement);
        }

        //adjust all of the coordinates based on how they are being scaled or not being scaled
        for (int i = 0; i< vertexCount; i++)
        {
            if (scaleZ)
            {
                if (bigBox)
                {
                    // MR cap: big mode used to span 12 m, which puts the surface through the
                    // ceiling and out past the walls of a real classroom. 3 m still reads as
                    // "big" next to the 1.2 m default but stays inside a room.
                    // The matching axes box is in LineDrawer/NetworkLineDrawer — all four
                    // SetAxesAutoScale big-mode call sites must stay in step with these numbers,
                    // or a client's local graph and its networked twin render at different sizes.
                    vertices[i].y = 1.5f * (vertices[i].y - zmin) / (zmax - zmin) - .75f;
                    vertices[i].x = 3f * (vertices[i].x - xmin) / (xmax - xmin) - 1.5f;
                    vertices[i].z = 3f * (vertices[i].z - ymin) / (ymax - ymin) - 1.5f;
                }
                else
                {
                    vertices[i].y = 1.2f * (vertices[i].y - zmin) / (zmax - zmin) - .6f;
                    vertices[i].x = 1.2f * (vertices[i].x - xmin) / (xmax - xmin) - .6f;
                    vertices[i].z = 1.2f * (vertices[i].z - ymin) / (ymax - ymin) - .6f;
                }

            }
            else
            {
                vertices[i].y = (vertices[i].y)*zIncrement;
                if (Mathf.Abs(vertices[i].y)>1000)
                {
                    throw new InvalidOperationException("Your z scale is too large");
                }
                vertices[i].x = (vertices[i].x) * xStep;
                vertices[i].z = (vertices[i].z) * yStep;
            }
        }

        if (!scaleZ)
        {
            Vector3 shift = new Vector3(-xStep * (xmin + xmax) / 2, -zIncrement * (zmax + zmin) / 2, -yStep * (ymax + ymin) / 2);
            this.transform.localPosition += shift;
        }


        // A list rather than a fixed array because a two-sheet surface drops the quads that reach
        // into the region where the radicand is negative. For an ordinary graph nothing is dropped
        // and the index sequence is exactly what the fixed array used to hold.
        List<int> triangles = new List<int>(triangleCount * 3 * (pmSqrt ? 2 : 1));
        AddSheetTriangles(triangles, 0, numPoints, valid);
        if (pmSqrt)
        {
            AddSheetTriangles(triangles, gridCount, numPoints, valid);
        }

        mesh.Clear();
        mesh.vertices = vertices;
        // subMeshCount explicitly, because Clear() drops it to 0 and SetTriangles -- unlike the
        // mesh.triangles setter this replaces -- bounds-checks the submesh index instead of
        // growing to fit, and would log "Submesh index is out of bounds" and draw nothing.
        mesh.subMeshCount = 1;
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateNormals();
    }

    /// <summary>
    /// Emits one grid of quads into <paramref name="triangles"/>, offset into the vertex array by
    /// <paramref name="baseVertex"/> so the upper and lower sheets of a plus-minus-root surface can
    /// share one call. <paramref name="valid"/> is indexed by the UPPER sheet's position -- a
    /// lattice point is valid or invalid for both sheets at once -- and a null array means every
    /// point is valid, which is the ordinary single-sheet case.
    ///
    /// A quad is emitted only when all four of its corners are valid, so the surface stops at the
    /// edge of the region rather than draping a flat sheet across it.
    /// </summary>
    private static void AddSheetTriangles(List<int> triangles, int baseVertex, int numPoints, bool[] valid)
    {
        int rowCount = numPoints + 1;
        int colCount = numPoints + 1;
        int startingVertex = 0;

        for (int i = 0; i < colCount - 1; i++)
        {
            for (int j = 0; j < rowCount - 1; j++)
            {
                int bottomLeft = startingVertex + j;
                int bottomRight = bottomLeft + 1;
                int topLeft = bottomLeft + rowCount;
                int topRight = topLeft + 1;

                if (valid != null && !(valid[bottomLeft] && valid[bottomRight] && valid[topLeft] && valid[topRight]))
                {
                    continue;
                }

                triangles.Add(baseVertex + bottomLeft);
                triangles.Add(baseVertex + topLeft);
                triangles.Add(baseVertex + bottomRight);

                triangles.Add(baseVertex + topLeft);
                triangles.Add(baseVertex + topRight);
                triangles.Add(baseVertex + bottomRight);
            }
            startingVertex += rowCount;
        }
    }
}
