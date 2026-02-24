using UnityEngine;

/// <summary>
/// Makes a sprite always face the camera (billboard effect)
/// Attach this to your pin prefab
/// </summary>
public class BillboardSprite : MonoBehaviour
{
    [Header("Settings")]
    [SerializeField] private bool lockYAxis = true; // Keep upright, only rotate on Y axis
    [SerializeField] private Vector3 offset = Vector3.zero; // Additional rotation offset
    
    private Camera mainCamera;
    
    void Start()
    {
        mainCamera = Camera.main;
        if (mainCamera == null)
            mainCamera = FindFirstObjectByType<Camera>();
    }
    
    void LateUpdate()
    {
        if (mainCamera == null) return;
        
        if (lockYAxis)
        {
            // Face camera but stay upright (like Pokemon GO pins)
            Vector3 directionToCamera = mainCamera.transform.position - transform.position;
            directionToCamera.y = 0; // Keep it horizontal
            
            if (directionToCamera.magnitude > 0.01f)
            {
                Quaternion targetRotation = Quaternion.LookRotation(directionToCamera);
                transform.rotation = targetRotation * Quaternion.Euler(offset);
            }
        }
        else
        {
            // Always face camera completely
            transform.LookAt(mainCamera.transform);
            transform.rotation *= Quaternion.Euler(offset);
        }
    }
}
