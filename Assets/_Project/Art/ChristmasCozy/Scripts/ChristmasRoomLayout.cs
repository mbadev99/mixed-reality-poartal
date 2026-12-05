
using System.Collections.Generic;
using UnityEngine;

public class ChristmasRoomLayout : MonoBehaviour
{
    [Header("Room Dimensions")]
    public float roomWidth = 4f;
    public float roomDepth = 4f;
    public float roomHeight = 3f;

    [Header("Layout Settings")]
    public float wallMargin = 0.05f;
    public float furnitureGap = 0.10f;
    public float modelRotationX = -89.98f;

    [Header("Rotation Corrections")]
    public float fireplaceYawOffset;
    public float firewoodYawOffset;
    public float treeYawOffset;
    public float giftYawOffset;
    public float teddyYawOffset;
    public float pianoYawOffset;
    public float garlandYawOffset;
    public float horseYawOffset;
    public float trainYawOffset;
    public float chairYawOffset;
    public float rugYawOffset;

    [Header("Decoration Settings")]
    public float garlandHeight = 2.2f;
    public float rugDistance = 0.15f;
    public float chairAngle = 45f;

    private readonly Dictionary<string, Transform> models =
        new Dictionary<string, Transform>();

    private readonly Dictionary<string, Bounds> placedBounds =
        new Dictionary<string, Bounds>();

    private readonly string[] modelNames =
    {
        "Fireplace",
        "Firewood_Basket",
        "Christmas_Tree_Indoor",
        "Gift_Pile",
        "Teddy_Bear",
        "Upright_Piano",
        "Wall_Garland",
        "Rocking_Horse",
        "Toy_Train",
        "Rocking_Chair",
        "Rug_Oval"
    };

    [ContextMenu("Generate Room Layout")]
    public void GenerateLayout()
    {
        if (roomWidth <= 0f ||
            roomDepth <= 0f ||
            roomHeight <= 0f)
        {
            Debug.LogWarning("Invalid room dimensions.");
            return;
        }

        if (!FindModels())
            return;

        placedBounds.Clear();

        float halfW = roomWidth * 0.5f;
        float halfD = roomDepth * 0.5f;

        // WALL 1 — FIREPLACE (+Z)

        Bounds tree = PrepareModel(
            "Christmas_Tree_Indoor",
            treeYawOffset);

        PlaceModel(
            "Christmas_Tree_Indoor",
            halfW - wallMargin - tree.extents.x,
            halfD - wallMargin - tree.extents.z,
            0f);

        Bounds treePlaced =
            placedBounds["Christmas_Tree_Indoor"];

        Bounds wood = PrepareModel(
            "Firewood_Basket",
            firewoodYawOffset);

        PlaceModel(
            "Firewood_Basket",
            treePlaced.min.x -
            furnitureGap - wood.extents.x,
            halfD - wallMargin - wood.extents.z,
            0f);

        Bounds woodPlaced =
            placedBounds["Firewood_Basket"];

        Bounds fireplace = PrepareModel(
            "Fireplace",
            180f + fireplaceYawOffset);

        PlaceModel(
            "Fireplace",
            woodPlaced.min.x -
            furnitureGap - fireplace.extents.x,
            halfD - wallMargin - fireplace.extents.z,
            0f);

        Bounds fireplacePlaced =
            placedBounds["Fireplace"];

        // Gifts in front of Christmas tree

        Bounds gifts = PrepareModel(
            "Gift_Pile",
            giftYawOffset);

        PlaceModel(
            "Gift_Pile",
            treePlaced.center.x,
            treePlaced.min.z -
            furnitureGap - gifts.extents.z,
            0f);

        Bounds giftsPlaced =
            placedBounds["Gift_Pile"];

        // Teddy bear next to gifts

        Bounds teddy = PrepareModel(
            "Teddy_Bear",
            180f + teddyYawOffset);

        PlaceModel(
            "Teddy_Bear",
            giftsPlaced.min.x -
            furnitureGap - teddy.extents.x,
            giftsPlaced.center.z,
            0f);

        // Rug in front of fireplace

        Bounds rug = PrepareModel(
            "Rug_Oval",
            rugYawOffset);

        PlaceModel(
            "Rug_Oval",
            fireplacePlaced.center.x,
            fireplacePlaced.min.z -
            rugDistance - rug.extents.z,
            0.005f);

        // WALL 2 — PIANO (+X)

        Bounds piano = PrepareModel(
            "Upright_Piano",
            -90f + pianoYawOffset);

        PlaceModel(
            "Upright_Piano",
            halfW - wallMargin - piano.extents.x,
            -roomDepth * 0.25f,
            0f);

        Bounds pianoPlaced =
            placedBounds["Upright_Piano"];

        // Christmas garland above piano

        Bounds garland = PrepareModel(
            "Wall_Garland",
            -90f + garlandYawOffset);

        float decorationY = Mathf.Max(
            garlandHeight - garland.extents.y,
            pianoPlaced.max.y + furnitureGap);

        PlaceModel(
            "Wall_Garland",
            halfW - 0.01f - garland.extents.x,
            pianoPlaced.center.z,
            decorationY);

        // WALL 3 — TOYS (-Z)

        Bounds horse = PrepareModel(
            "Rocking_Horse",
            horseYawOffset);

        PlaceModel(
            "Rocking_Horse",
            -roomWidth * 0.40f,
            -halfD + wallMargin + horse.extents.z,
            0f);

        Bounds train = PrepareModel(
            "Toy_Train",
            trainYawOffset);

        PlaceModel(
            "Toy_Train",
            -roomWidth * 0.05f,
            -halfD + wallMargin + train.extents.z,
            0f);

        // WALL 4 — ROCKING CHAIR (-X)

        Bounds chair = PrepareModel(
            "Rocking_Chair",
            chairAngle + chairYawOffset);

        Bounds rugPlaced =
            placedBounds["Rug_Oval"];

        PlaceModel(
            "Rocking_Chair",
            -halfW + wallMargin + chair.extents.x,
            rugPlaced.center.z,
            0f);

        ValidateLayout();

        Debug.Log(
            $"Christmas room generated: " +
            $"{roomWidth:F2} x {roomDepth:F2} m. " +
            $"All {models.Count} models are active.");
    }

    public void ConfigureRoom(
        Vector3 position,
        Quaternion rotation,
        float width,
        float depth,
        float height)
    {
        transform.SetPositionAndRotation(
            position, rotation);

        roomWidth = width;
        roomDepth = depth;
        roomHeight = height;

        GenerateLayout();
    }

    private bool FindModels()
    {
        models.Clear();

        bool allFound = true;

        foreach (string modelName in modelNames)
        {
            Transform model = transform.Find(modelName);

            if (model == null)
            {
                Debug.LogError(
                    $"Christmas model not found: {modelName}",
                    this);

                allFound = false;
                continue;
            }

            models.Add(modelName, model);
        }

        if (!allFound)
            return false;

        foreach (Transform model in models.Values)
        {
            model.gameObject.SetActive(true);
        }

        return true;
    }

    private Bounds PrepareModel(
        string modelName,
        float yaw)
    {
        Transform model = models[modelName];

        model.localPosition = Vector3.zero;

        model.localRotation =
            Quaternion.Euler(0f, yaw, 0f) *
            Quaternion.Euler(modelRotationX, 0f, 0f);

        // Preserve the existing model scale.

        return GetLocalBounds(model);
    }

    private void PlaceModel(
        string modelName,
        float centerX,
        float centerZ,
        float bottomY)
    {
        Transform model = models[modelName];

        Bounds bounds = GetLocalBounds(model);

        model.localPosition += new Vector3(
            centerX - bounds.center.x,
            bottomY - bounds.min.y,
            centerZ - bounds.center.z);

        placedBounds[modelName] =
            GetLocalBounds(model);
    }

    private Bounds GetLocalBounds(Transform model)
    {
        Bounds result = new Bounds();
        bool initialized = false;

        MeshFilter[] filters =
            model.GetComponentsInChildren<MeshFilter>(true);

        foreach (MeshFilter filter in filters)
        {
            if (filter.sharedMesh == null)
                continue;

            Bounds meshBounds =
                filter.sharedMesh.bounds;

            Matrix4x4 matrix =
                transform.worldToLocalMatrix *
                filter.transform.localToWorldMatrix;

            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3(
                    (i & 1) == 0
                        ? meshBounds.min.x
                        : meshBounds.max.x,

                    (i & 2) == 0
                        ? meshBounds.min.y
                        : meshBounds.max.y,

                    (i & 4) == 0
                        ? meshBounds.min.z
                        : meshBounds.max.z);

                Vector3 localPoint =
                    matrix.MultiplyPoint3x4(corner);

                if (!initialized)
                {
                    result = new Bounds(
                        localPoint,
                        Vector3.zero);

                    initialized = true;
                }
                else
                {
                    result.Encapsulate(localPoint);
                }
            }
        }

        if (!initialized)
        {
            Debug.LogWarning(
                $"No mesh bounds found: {model.name}",
                model);
        }

        return result;
    }

    private void ValidateLayout()
    {
        float halfW = roomWidth * 0.5f;
        float halfD = roomDepth * 0.5f;

        const float tolerance = 0.01f;

        foreach (var item in placedBounds)
        {
            Bounds bounds = item.Value;

            bool outsideRoom =
                bounds.min.x < -halfW - tolerance ||
                bounds.max.x > halfW + tolerance ||
                bounds.min.z < -halfD - tolerance ||
                bounds.max.z > halfD + tolerance ||
                bounds.min.y < -tolerance ||
                bounds.max.y > roomHeight + tolerance;

            if (outsideRoom)
            {
                Debug.LogWarning(
                    $"{item.Key} extends outside the room. " +
                    "The model remains active.",
                    this);
            }
        }

        List<string> names =
            new List<string>(placedBounds.Keys);

        for (int i = 0; i < names.Count; i++)
        {
            for (int j = i + 1; j < names.Count; j++)
            {
                string first = names[i];
                string second = names[j];

                // Furniture may intentionally overlap the rug.

                if (first == "Rug_Oval" ||
                    second == "Rug_Oval")
                    continue;

                Bounds a = placedBounds[first];
                Bounds b = placedBounds[second];

                if (a.Intersects(b))
                {
                    Debug.LogWarning(
                        $"Possible overlap: {first} / {second}. " +
                        "Both models remain active.",
                        this);
                }
            }
        }
    }
}
