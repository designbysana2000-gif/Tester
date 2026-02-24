using UnityEngine;
using UnityEngine.XR.ARFoundation;
using Google.XR.ARCoreExtensions;
using System.Collections.Generic;

public class PokemonSpawnManager : MonoBehaviour
{
    [Header("AR Components")]
    [SerializeField] private AREarthManager earthManager;
    [SerializeField] private ARAnchorManager anchorManager;
    
    [Header("Pokemon Settings")]
    [SerializeField] private GameObject[] pokemonPrefabs;
    [SerializeField] private int pokemonToSpawn = 5;
    
    [Header("Spawn Distance Settings")]
    [SerializeField] private float minDistanceMeters = 10f;
    [SerializeField] private float maxDistanceMeters = 400f;
    
    [Header("Editor Test Mode")]
    [SerializeField] private bool enableEditorMode = true;
    [SerializeField] private Transform editorCamera;
    [SerializeField] private float editorSpawnHeight = 1.5f;
    [SerializeField] private bool spawnOnStartInEditor = true;
    
    private List<ARGeospatialAnchor> spawnedAnchors = new List<ARGeospatialAnchor>();
    private List<GameObject> editorSpawnedObjects = new List<GameObject>();
    private bool hasSpawned = false;

    void Start()
    {
        // Find components if not assigned
        if (earthManager == null)
            earthManager = FindFirstObjectByType<AREarthManager>();
        
        if (anchorManager == null)
            anchorManager = FindFirstObjectByType<ARAnchorManager>();
        
        if (editorCamera == null)
            editorCamera = Camera.main.transform;

        if (Application.isEditor)
        {
            if (enableEditorMode && spawnOnStartInEditor)
            {
                Invoke(nameof(SpawnInEditor), 0.5f);
            }
        }
    }

    void Update()
    {
        if (Application.isEditor)
        {
            // In Editor, use test mode
            if (enableEditorMode && !hasSpawned && Input.GetKeyDown(KeyCode.Space))
            {
                SpawnInEditor();
            }
        }
        else
        {
            // On device, wait for Geospatial tracking
            if (!hasSpawned && IsGeospatialReady())
            {
                SpawnPokemonAroundUser();
                hasSpawned = true;
            }
        }
    }

    bool IsGeospatialReady()
    {
        if (Application.isEditor)
            return false; // Never use real geospatial in editor
        
        if (earthManager == null)
            return false;

        var earthState = earthManager.EarthState;
        
        if (earthState != EarthState.Enabled)
            return false;

        GeospatialPose pose = earthManager.CameraGeospatialPose;
        
        return pose.HorizontalAccuracy < 100;
    }

    // Editor-only spawn mode
    void SpawnInEditor()
    {
        if (!Application.isEditor) return;
        
        if (pokemonPrefabs == null || pokemonPrefabs.Length == 0)
        {
            Debug.LogError("No Pokemon prefabs assigned!");
            return;
        }

        if (editorCamera == null)
        {
            Debug.LogError("No camera found for Editor mode!");
            return;
        }

        ClearEditorSpawns();

        Debug.Log("=== EDITOR MODE: Spawning Pokemon ===");

        for (int i = 0; i < pokemonToSpawn; i++)
        {
            // Random distance and direction
            float distance = Random.Range(minDistanceMeters, maxDistanceMeters);
            float bearing = Random.Range(0f, 360f);

            // Calculate position relative to camera
            Vector3 direction = Quaternion.Euler(0, bearing, 0) * Vector3.forward;
            Vector3 spawnPosition = editorCamera.position + (direction * distance);
            spawnPosition.y = editorSpawnHeight;

            // Random Pokemon
            GameObject pokemonPrefab = pokemonPrefabs[Random.Range(0, pokemonPrefabs.Length)];

            // Spawn in editor
            GameObject pokemon = Instantiate(pokemonPrefab, spawnPosition, Quaternion.identity);
            pokemon.name = $"{pokemonPrefab.name}_Editor_{i} ({distance:F1}m)";
            editorSpawnedObjects.Add(pokemon);

            Debug.Log($"Editor Spawn: {pokemon.name} at {distance:F1}m, bearing {bearing:F0}°");
        }

        hasSpawned = true;
        Debug.Log($"=== Editor spawned {editorSpawnedObjects.Count} Pokemon ===");
        Debug.Log("Press SPACE to respawn in new locations");
    }

    // Device-only geospatial spawn
    void SpawnPokemonAroundUser()
    {
        if (Application.isEditor) return;
        
        GeospatialPose userPose = earthManager.CameraGeospatialPose;
        
        if (userPose.OrientationYawAccuracy > 25 || userPose.HorizontalAccuracy > 20)
        {
            Debug.LogWarning("Geospatial accuracy too low. Waiting for better tracking...");
            hasSpawned = false;
            return;
        }

        double userLatitude = userPose.Latitude;
        double userLongitude = userPose.Longitude;
        double userAltitude = userPose.Altitude;

        Debug.Log($"User Location: Lat {userLatitude}, Lon {userLongitude}, Alt {userAltitude}");

        for (int i = 0; i < pokemonToSpawn; i++)
        {
            float distance = Random.Range(minDistanceMeters, maxDistanceMeters);
            float bearing = Random.Range(0f, 360f);

            (double newLat, double newLon) = CalculateDestinationPoint(
                userLatitude, 
                userLongitude, 
                distance, 
                bearing
            );

            GameObject pokemonPrefab = pokemonPrefabs[Random.Range(0, pokemonPrefabs.Length)];

            ARGeospatialAnchor anchor = anchorManager.AddAnchor(
                newLat,
                newLon,
                userAltitude,
                Quaternion.identity
            );

            if (anchor != null)
            {
                GameObject pokemon = Instantiate(pokemonPrefab, anchor.transform);
                spawnedAnchors.Add(anchor);
                
                Debug.Log($"Spawned {pokemonPrefab.name} at {distance}m away (Lat: {newLat}, Lon: {newLon})");
            }
            else
            {
                Debug.LogError($"Failed to create anchor at Lat: {newLat}, Lon: {newLon}");
            }
        }

        Debug.Log($"Successfully spawned {spawnedAnchors.Count} Pokemon around user!");
    }

    (double, double) CalculateDestinationPoint(double lat, double lon, float distanceMeters, float bearingDegrees)
    {
        const double earthRadiusMeters = 6371000;
        
        double latRad = lat * Mathf.Deg2Rad;
        double lonRad = lon * Mathf.Deg2Rad;
        double bearingRad = bearingDegrees * Mathf.Deg2Rad;
        
        double angularDistance = distanceMeters / earthRadiusMeters;
        
        double newLatRad = Mathf.Asin(
            Mathf.Sin((float)latRad) * Mathf.Cos((float)angularDistance) +
            Mathf.Cos((float)latRad) * Mathf.Sin((float)angularDistance) * Mathf.Cos((float)bearingRad)
        );
        
        double newLonRad = lonRad + Mathf.Atan2(
            Mathf.Sin((float)bearingRad) * Mathf.Sin((float)angularDistance) * Mathf.Cos((float)latRad),
            Mathf.Cos((float)angularDistance) - Mathf.Sin((float)latRad) * Mathf.Sin((float)newLatRad)
        );
        
        double newLat = newLatRad * Mathf.Rad2Deg;
        double newLon = newLonRad * Mathf.Rad2Deg;
        
        return (newLat, newLon);
    }

    public void ClearEditorSpawns()
    {
        if (!Application.isEditor) return;
        
        foreach (var obj in editorSpawnedObjects)
        {
            if (obj != null)
                DestroyImmediate(obj);
        }
        editorSpawnedObjects.Clear();
        hasSpawned = false;
    }

    public void ClearPokemon()
    {
        if (Application.isEditor)
        {
            ClearEditorSpawns();
        }
        else
        {
            foreach (var anchor in spawnedAnchors)
            {
                if (anchor != null)
                    Destroy(anchor.gameObject);
            }
            spawnedAnchors.Clear();
            hasSpawned = false;
        }
    }

    void OnDestroy()
    {
        ClearPokemon();
    }
}
