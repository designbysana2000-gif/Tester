using UnityEngine;
using UnityEngine.XR.ARFoundation;
using Google.XR.ARCoreExtensions;
using Mapbox.Unity.Map;
using Mapbox.Utils;
using System.Collections;
using System.Collections.Generic;

/// <summary>
/// Bridges ARCore Geospatial Creator with Mapbox SDK
/// Spawns objects using GPS coordinates that work on both the Mapbox map and in AR
/// Includes collision avoidance with buildings and manual pin positioning
/// First element (index 0) is automatically locked and follows the player
/// </summary>
public class MapboxARCoreBridge : MonoBehaviour
{
    [Header("AR Components")]
    [SerializeField] private AREarthManager earthManager;
    [SerializeField] private ARAnchorManager anchorManager;
    [SerializeField] private ARSessionOrigin arSessionOrigin;
    
    [Header("Mapbox Components")]
    [SerializeField] private AbstractMap mapboxMap;
    
    [Header("Spawn Settings")]
    [SerializeField] private GameObject[] objectPrefabs;
    [SerializeField] private int objectsToSpawn = 6;
    [SerializeField] private float pinScale = 10f; // Adjust this to resize pins
    
    [Header("Pokemon GO Distances")]
    [SerializeField] private float[] spawnDistances = { 2.8f, 14f, 168f, 420f, 840f, 1260f };
    
    [Header("View Mode")]
    [SerializeField] private bool useMapView = true;
    [SerializeField] private Camera mapCamera;
    [SerializeField] private Camera arCamera;
    
    [Header("Follow Settings (First Element Only)")]
    [SerializeField] private bool enableFollowObject = true;
    [SerializeField] private float followDistance = 5f;
    [SerializeField] private float followHeight = 0f;
    
    [Header("Collision Avoidance")]
    [SerializeField] private bool avoidBuildings = true;
    [SerializeField] private float collisionCheckRadius = 2f;
    [SerializeField] private int maxRetryAttempts = 10;
    [SerializeField] private float retrySpreadRadius = 20f;
    [SerializeField] private LayerMask buildingLayerMask;
    [SerializeField] private float raycastHeight = 50f;
    
    [Header("Manual Pin Control")]
    [SerializeField] private bool enableManualControl = true;
    
    [Header("Editor Test Mode")]
    [SerializeField] private bool enableEditorMode = true;
    [SerializeField] private float editorSpawnHeight = 2f;
    
    private List<SpawnedObject> spawnedObjects = new List<SpawnedObject>();
    private bool hasSpawned = false;
    private Vector2d centerCoordinate;
    
    // Manual control state
    private SpawnedObject selectedPin = null;
    private bool isDragging = false;
    private float originalPinHeight;

    [System.Serializable]
    public class SpawnedObject
    {
        public GameObject mapInstance;
        public ARGeospatialAnchor arAnchor;
        public Vector2d gpsCoordinate;
        public float altitude;
        public bool isFollowObject = false;
        public bool isLocked = false;
        public int index; // Track the spawn index
    }

    void Start()
    {
        InitializeComponents();
        
        if (Application.isEditor)
        {
            useMapView = true;
            SetViewMode(true);
            
            if (enableEditorMode)
            {
                Debug.Log("Editor mode enabled - spawning on Mapbox map");
                Invoke(nameof(SpawnObjectsEditor), 1.0f);
            }
        }
        else
        {
            SetViewMode(useMapView);
            StartCoroutine(WaitAndSpawn());
        }
    }

    void Update()
    {
        if (enableFollowObject && hasSpawned)
            UpdateFollowObject();
        
        if (enableManualControl && hasSpawned)
            HandlePinInput();
    }

    void InitializeComponents()
    {
        if (earthManager == null)
            earthManager = FindFirstObjectByType<AREarthManager>();
        if (anchorManager == null)
            anchorManager = FindFirstObjectByType<ARAnchorManager>();
        if (arSessionOrigin == null)
            arSessionOrigin = FindFirstObjectByType<ARSessionOrigin>();
        if (mapboxMap == null)
            mapboxMap = FindFirstObjectByType<AbstractMap>();
        
        Camera[] allCameras = FindObjectsOfType<Camera>();
        
        if (mapCamera == null && allCameras.Length > 0)
        {
            mapCamera = allCameras[0];
            Debug.Log($"Map Camera assigned: {mapCamera.name}");
        }
        
        if (arCamera == null && allCameras.Length > 1)
            arCamera = allCameras[1];
        else if (arCamera == null)
            arCamera = mapCamera;
        
        if (mapCamera != null)
            mapCamera.enabled = true;
        
        if (mapboxMap != null)
        {
            centerCoordinate = mapboxMap.CenterLatitudeLongitude;
            Debug.Log($"Mapbox center: {centerCoordinate.x}, {centerCoordinate.y}");
        }
    }

    // ===================== COLLISION AVOIDANCE =====================

    bool IsInsideBuilding(Vector3 position)
    {
        if (!avoidBuildings) return false;
        
        Vector3 rayStart = new Vector3(position.x, position.y + raycastHeight, position.z);
        
        if (Physics.Raycast(rayStart, Vector3.down, out RaycastHit hit, raycastHeight + 10f, buildingLayerMask))
        {
            if (Mathf.Abs(hit.point.y - position.y) < 1f)
            {
                Debug.Log($"⚠️ Collision detected at {position} - hit {hit.collider.name}");
                return true;
            }
        }
        
        Collider[] overlaps = Physics.OverlapSphere(position, collisionCheckRadius, buildingLayerMask);
        if (overlaps.Length > 0)
        {
            Debug.Log($"⚠️ Overlap detected at {position} - {overlaps.Length} colliders");
            return true;
        }
        
        return false;
    }

    Vector3 FindValidSpawnPosition(Vector3 initialPosition)
    {
        if (!avoidBuildings) return initialPosition;
        
        if (!IsInsideBuilding(initialPosition))
            return initialPosition;
        
        Debug.Log($"Initial position inside building, searching for valid spot...");
        
        for (int attempt = 0; attempt < maxRetryAttempts; attempt++)
        {
            float angle = attempt * (360f / maxRetryAttempts);
            float radius = retrySpreadRadius * (attempt + 1f) / maxRetryAttempts;
            
            Vector3 offset = new Vector3(
                Mathf.Sin(angle * Mathf.Deg2Rad) * radius,
                0,
                Mathf.Cos(angle * Mathf.Deg2Rad) * radius
            );
            
            Vector3 candidatePos = initialPosition + offset;
            candidatePos.y = initialPosition.y;
            
            if (!IsInsideBuilding(candidatePos))
            {
                Debug.Log($"✓ Found valid position on attempt {attempt + 1}");
                return candidatePos;
            }
        }
        
        Debug.LogWarning($"⚠️ Could not find collision-free position after {maxRetryAttempts} attempts");
        return initialPosition;
    }

    // ===================== MANUAL PIN CONTROL =====================

    void HandlePinInput()
    {
        if (Application.isEditor)
        {
            if (Input.GetMouseButtonDown(0))
            {
                SelectPin();
            }
            
            if (Input.GetMouseButton(0) && isDragging && selectedPin != null)
            {
                DragPin();
            }
            
            if (Input.GetMouseButtonUp(0))
            {
                if (isDragging && selectedPin != null)
                {
                    DropPin();
                }
                isDragging = false;
                selectedPin = null;
            }
        }
        else
        {
            if (Input.touchCount == 1)
            {
                Touch touch = Input.GetTouch(0);
                
                switch (touch.phase)
                {
                    case TouchPhase.Began:
                        SelectPin();
                        break;
                    case TouchPhase.Moved:
                        if (isDragging && selectedPin != null)
                            DragPin();
                        break;
                    case TouchPhase.Ended:
                    case TouchPhase.Canceled:
                        if (isDragging && selectedPin != null)
                            DropPin();
                        isDragging = false;
                        selectedPin = null;
                        break;
                }
            }
        }
    }

    void SelectPin()
    {
        Ray ray = mapCamera.ScreenPointToRay(Input.mousePosition);
        if (!Application.isEditor && Input.touchCount > 0)
            ray = mapCamera.ScreenPointToRay(Input.GetTouch(0).position);
        
        if (Physics.Raycast(ray, out RaycastHit hit))
        {
            foreach (var obj in spawnedObjects)
            {
                if (obj.mapInstance == null) continue;
                
                // Skip locked objects (index 0 and follow object)
                if (obj.isLocked || obj.isFollowObject)
                {
                    if (hit.collider.gameObject == obj.mapInstance || 
                        hit.collider.transform.IsChildOf(obj.mapInstance.transform))
                    {
                        Debug.Log($"🔒 Cannot move {obj.mapInstance.name} - it is locked");
                        return;
                    }
                    continue;
                }
                
                if (hit.collider.gameObject == obj.mapInstance || 
                    hit.collider.transform.IsChildOf(obj.mapInstance.transform))
                {
                    selectedPin = obj;
                    isDragging = true;
                    originalPinHeight = obj.mapInstance.transform.position.y;
                    Debug.Log($"📌 Selected pin {obj.index}: {obj.mapInstance.name}");
                    return;
                }
            }
        }
    }

    void DragPin()
    {
        if (selectedPin == null || selectedPin.mapInstance == null) return;
        
        Ray ray = mapCamera.ScreenPointToRay(Input.mousePosition);
        if (!Application.isEditor && Input.touchCount > 0)
            ray = mapCamera.ScreenPointToRay(Input.GetTouch(0).position);
        
        Plane dragPlane = new Plane(Vector3.up, selectedPin.mapInstance.transform.position);
        
        if (dragPlane.Raycast(ray, out float distance))
        {
            Vector3 newPos = ray.GetPoint(distance);
            newPos.y = originalPinHeight;
            selectedPin.mapInstance.transform.position = newPos;
        }
    }

    void DropPin()
    {
        if (selectedPin == null || selectedPin.mapInstance == null) return;
        
        Vector3 dropPos = selectedPin.mapInstance.transform.position;
        
        Vector3 validPos = FindValidSpawnPosition(dropPos);
        validPos.y = originalPinHeight;
        selectedPin.mapInstance.transform.position = validPos;
        
        selectedPin.gpsCoordinate = mapboxMap.WorldToGeoPosition(validPos);
        
        Debug.Log($"📌 Dropped pin {selectedPin.index} at GPS({selectedPin.gpsCoordinate.x}, {selectedPin.gpsCoordinate.y})");
    }

    public void LockPin(int index)
    {
        if (index >= 0 && index < spawnedObjects.Count)
        {
            spawnedObjects[index].isLocked = true;
            Debug.Log($"🔒 Locked pin {index}: {spawnedObjects[index].mapInstance.name}");
        }
    }

    public void UnlockPin(int index)
    {
        // Don't allow unlocking the first element
        if (index == 0)
        {
            Debug.LogWarning($"⚠️ Cannot unlock pin 0 - it is the player/follow object");
            return;
        }
        
        if (index >= 0 && index < spawnedObjects.Count)
        {
            spawnedObjects[index].isLocked = false;
            Debug.Log($"🔓 Unlocked pin {index}: {spawnedObjects[index].mapInstance.name}");
        }
    }

    public void SetPinPosition(int index, double lat, double lng)
    {
        if (index < 0 || index >= spawnedObjects.Count) return;
        if (spawnedObjects[index].isLocked)
        {
            Debug.LogWarning($"⚠️ Cannot move locked pin {index}");
            return;
        }
        
        Vector2d gpsCoord = new Vector2d(lat, lng);
        Vector3 worldPos = mapboxMap.GeoToWorldPosition(gpsCoord);
        worldPos.y = editorSpawnHeight;
        
        Vector3 validPos = FindValidSpawnPosition(worldPos);
        validPos.y = editorSpawnHeight;
        
        spawnedObjects[index].mapInstance.transform.position = validPos;
        spawnedObjects[index].gpsCoordinate = gpsCoord;
        
        Debug.Log($"📌 Moved pin {index} to GPS({lat}, {lng})");
    }

    // ===================== SPAWNING =====================

    System.Collections.IEnumerator WaitAndSpawn()
    {
        while (mapboxMap != null && !mapboxMap.IsAccessTokenValid)
            yield return new WaitForSeconds(0.5f);
        
        Debug.Log("Mapbox ready!");
        
        while (!IsGeospatialReady())
            yield return new WaitForSeconds(0.5f);
        
        Debug.Log("Geospatial ready!");
        
        GeospatialPose userPose = earthManager.CameraGeospatialPose;
        centerCoordinate = new Vector2d(userPose.Latitude, userPose.Longitude);
        
        if (mapboxMap != null)
            mapboxMap.UpdateMap(centerCoordinate, mapboxMap.Zoom);
        
        SpawnObjectsDevice();
    }

    bool IsGeospatialReady()
    {
        if (Application.isEditor)
            return false;
        
        if (earthManager == null) return false;
        if (earthManager.EarthState != EarthState.Enabled) return false;
        GeospatialPose pose = earthManager.CameraGeospatialPose;
        return pose.HorizontalAccuracy < 100;
    }

    void SpawnObjectsEditor()
    {
        if (!Application.isEditor) return;
        
        if (objectPrefabs == null || objectPrefabs.Length == 0)
        {
            Debug.LogError("❌ No object prefabs assigned!");
            return;
        }
        if (mapboxMap == null)
        {
            Debug.LogError("❌ Mapbox map not found!");
            return;
        }

        Debug.Log("=== EDITOR MODE: Spawning objects on Mapbox ===");
        centerCoordinate = mapboxMap.CenterLatitudeLongitude;
        
        if (mapCamera != null)
        {
            Vector3 mapCenterWorld = mapboxMap.GeoToWorldPosition(centerCoordinate);
            mapCamera.transform.position = mapCenterWorld + new Vector3(0, 500, 0);
            mapCamera.transform.rotation = Quaternion.Euler(90, 0, 0);
            Debug.Log($"Camera positioned at: {mapCamera.transform.position}");
        }
        
        for (int i = 0; i < Mathf.Min(objectsToSpawn, spawnDistances.Length); i++)
        {
            float distance = spawnDistances[i];
            float bearing = Random.Range(0f, 360f);
            
            Vector2d gpsCoord = CalculateDestinationPoint(
                centerCoordinate.x, centerCoordinate.y, distance, bearing
            );
            
            Vector3 mapPosition = mapboxMap.GeoToWorldPosition(gpsCoord);
            mapPosition.y = editorSpawnHeight;
            
            Vector3 validPosition = FindValidSpawnPosition(mapPosition);
            validPosition.y = editorSpawnHeight;
            
            GameObject prefab = objectPrefabs[i % objectPrefabs.Length];
            GameObject mapObj = Instantiate(prefab, validPosition, Quaternion.identity);
            mapObj.transform.SetParent(mapboxMap.transform, true);
            mapObj.name = $"{prefab.name}_{i}_{distance:F0}m";
            mapObj.transform.localScale = Vector3.one * pinScale;
            
            if (mapObj.GetComponent<Collider>() == null)
            {
                BoxCollider pinCollider = mapObj.AddComponent<BoxCollider>();
                pinCollider.size = Vector3.one * 2f;
            }
            
            // First element (index 0) is locked and follows player
            bool isFirstElement = (i == 0);
            
            SpawnedObject spawnedObj = new SpawnedObject
            {
                mapInstance = mapObj,
                gpsCoordinate = gpsCoord,
                altitude = 0,
                isFollowObject = isFirstElement && enableFollowObject,
                isLocked = isFirstElement, // Automatically lock first element
                index = i
            };
            spawnedObjects.Add(spawnedObj);
            
            string lockStatus = isFirstElement ? "🔒 LOCKED (Player)" : "🔓 Movable";
            Debug.Log($"✓ [{i}] Spawned {prefab.name} at {distance:F0}m -> {lockStatus}");
        }
        
        hasSpawned = true;
        Debug.Log($"=== COMPLETE: Spawned {spawnedObjects.Count} objects ===");
        Debug.Log("💡 Element 0 is LOCKED and follows player. Elements 1+ can be dragged!");
    }

    void SpawnObjectsDevice()
    {
        if (Application.isEditor) return;
        
        if (objectPrefabs == null || objectPrefabs.Length == 0)
        {
            Debug.LogError("No object prefabs assigned!");
            return;
        }

        GeospatialPose userPose = earthManager.CameraGeospatialPose;
        if (userPose.OrientationYawAccuracy > 25 || userPose.HorizontalAccuracy > 20)
        {
            Debug.LogWarning("Geospatial accuracy too low!");
            return;
        }

        double userLat = userPose.Latitude;
        double userLng = userPose.Longitude;
        double userAlt = userPose.Altitude;
        
        for (int i = 0; i < Mathf.Min(objectsToSpawn, spawnDistances.Length); i++)
        {
            float distance = spawnDistances[i];
            float bearing = Random.Range(0f, 360f);
            
            Vector2d gpsCoord = CalculateDestinationPoint(userLat, userLng, distance, bearing);
            GameObject prefab = objectPrefabs[i % objectPrefabs.Length];
            
            Vector3 mapPosition = mapboxMap.GeoToWorldPosition(gpsCoord);
            mapPosition.y = 2f;
            Vector3 validPosition = FindValidSpawnPosition(mapPosition);
            validPosition.y = 2f;
            
            GameObject mapObj = Instantiate(prefab, validPosition, Quaternion.identity);
            mapObj.transform.SetParent(mapboxMap.transform, true);
            mapObj.name = $"{prefab.name}_Map_{i}_{distance:F0}m";
            
            ARGeospatialAnchor arAnchor = anchorManager.AddAnchor(
                gpsCoord.x, gpsCoord.y, userAlt, Quaternion.identity
            );
            
            if (arAnchor != null)
            {
                GameObject arObj = Instantiate(prefab, arAnchor.transform);
                arObj.name = $"{prefab.name}_AR_{i}_{distance:F0}m";
                
                bool isFirstElement = (i == 0);
                
                spawnedObjects.Add(new SpawnedObject
                {
                    mapInstance = mapObj,
                    arAnchor = arAnchor,
                    gpsCoordinate = gpsCoord,
                    altitude = (float)userAlt,
                    isFollowObject = isFirstElement && enableFollowObject,
                    isLocked = isFirstElement,
                    index = i
                });
            }
        }
        
        hasSpawned = true;
        Debug.Log($"Successfully spawned {spawnedObjects.Count} objects!");
    }

    // ===================== FOLLOW OBJECT =====================

    void UpdateFollowObject()
    {
        // Only the first element (index 0) follows
        if (spawnedObjects.Count == 0) return;

        SpawnedObject followObj = spawnedObjects[0];
        if (followObj.mapInstance == null || !followObj.isFollowObject) return;

        if (Application.isEditor)
        {
            if (mapCamera != null)
            {
                Vector3 cameraForward = mapCamera.transform.forward;
                cameraForward.y = 0;
                cameraForward.Normalize();

                Vector3 targetPos = mapCamera.transform.position + (cameraForward * followDistance);
                targetPos.y = mapCamera.transform.position.y + followHeight;

                followObj.mapInstance.transform.position = targetPos;

                Vector3 dirToCamera = mapCamera.transform.position - followObj.mapInstance.transform.position;
                dirToCamera.y = 0;
                if (dirToCamera.magnitude > 0.01f)
                    followObj.mapInstance.transform.rotation = Quaternion.LookRotation(dirToCamera);
            }
        }
        else
        {
            if (earthManager != null && mapboxMap != null && arCamera != null)
            {
                GeospatialPose userPose = earthManager.CameraGeospatialPose;
                
                Vector3 cameraForward = arCamera.transform.forward;
                cameraForward.y = 0;
                cameraForward.Normalize();
                
                float bearing = Vector3.SignedAngle(Vector3.forward, cameraForward, Vector3.up);
                Vector2d newCoord = CalculateDestinationPoint(
                    userPose.Latitude, userPose.Longitude, followDistance, bearing
                );
                
                Vector3 mapPos = mapboxMap.GeoToWorldPosition(newCoord);
                mapPos.y = arCamera.transform.position.y + followHeight;
                followObj.mapInstance.transform.position = mapPos;
                
                if (followObj.arAnchor != null)
                {
                    Transform arChild = followObj.arAnchor.transform.GetChild(0);
                    if (arChild != null)
                    {
                        Vector3 localPos = arCamera.transform.forward * followDistance;
                        localPos.y = followHeight;
                        arChild.localPosition = localPos;
                    }
                }
            }
        }
    }

    // ===================== VIEW MODE =====================

    public void SetViewMode(bool mapView)
    {
        useMapView = mapView;
        
        if (mapCamera != null && arCamera != null && mapCamera != arCamera)
        {
            mapCamera.enabled = mapView;
            arCamera.enabled = !mapView;
        }
        else if (mapCamera != null)
        {
            mapCamera.enabled = true;
        }
        
        foreach (var obj in spawnedObjects)
        {
            if (obj.mapInstance != null)
                obj.mapInstance.SetActive(mapView);
            if (obj.arAnchor != null)
                obj.arAnchor.gameObject.SetActive(!mapView);
        }
        
        Debug.Log($"View mode: {(mapView ? "MAP" : "AR")}");
    }

    public void ToggleViewMode()
    {
        SetViewMode(!useMapView);
    }

    // ===================== UTILITY =====================

    Vector2d CalculateDestinationPoint(double lat, double lng, float distanceMeters, float bearingDegrees)
    {
        const double earthRadiusMeters = 6371000;
        
        double latRad = lat * Mathf.Deg2Rad;
        double lngRad = lng * Mathf.Deg2Rad;
        double bearingRad = bearingDegrees * Mathf.Deg2Rad;
        double angularDistance = distanceMeters / earthRadiusMeters;
        
        double newLatRad = Mathf.Asin(
            Mathf.Sin((float)latRad) * Mathf.Cos((float)angularDistance) +
            Mathf.Cos((float)latRad) * Mathf.Sin((float)angularDistance) * Mathf.Cos((float)bearingRad)
        );
        
        double newLngRad = lngRad + Mathf.Atan2(
            Mathf.Sin((float)bearingRad) * Mathf.Sin((float)angularDistance) * Mathf.Cos((float)latRad),
            Mathf.Cos((float)angularDistance) - Mathf.Sin((float)latRad) * Mathf.Sin((float)newLatRad)
        );
        
        return new Vector2d(newLatRad * Mathf.Rad2Deg, newLngRad * Mathf.Rad2Deg);
    }

    public void ClearAllObjects()
    {
        foreach (var obj in spawnedObjects)
        {
            if (obj.mapInstance != null)
                Destroy(obj.mapInstance);
            if (obj.arAnchor != null)
                Destroy(obj.arAnchor.gameObject);
        }
        spawnedObjects.Clear();
        hasSpawned = false;
    }

    void OnDestroy()
    {
        ClearAllObjects();
    }
}