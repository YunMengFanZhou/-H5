using System.Collections.Generic;
using UnityEngine;

public class ObjectListSwitcher : MonoBehaviour
{
    [Header("列表1")]
    [SerializeField]
    private List<GameObject> list1 = new List<GameObject>();

    [Header("列表2")]
    [SerializeField]
    private List<GameObject> list2 = new List<GameObject>();


    private void Awake()
    {
        // 默认显示列表1，隐藏列表2
        ShowList1();
    }
    /// <summary>
    /// 显示列表1，隐藏列表2
    /// </summary>
    public void ShowList1()
    {
        SetListActive(list1, true);
        SetListActive(list2, false);
    }

    /// <summary>
    /// 显示列表2，隐藏列表1
    /// </summary>
    public void ShowList2()
    {
        SetListActive(list1, false);
        SetListActive(list2, true);
    }

    private void SetListActive(List<GameObject> objects, bool active)
    {
        foreach (GameObject obj in objects)
        {
            if (obj != null)
            {
                obj.SetActive(active);
            }
        }
    }
}