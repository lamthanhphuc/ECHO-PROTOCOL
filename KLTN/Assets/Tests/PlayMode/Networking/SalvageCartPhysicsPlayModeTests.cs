using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
public class SalvageCartPhysicsPlayModeTests
{
 [UnityTest] public IEnumerator SmallCargoRestsInsideOpenTray()
 {
  var cart=Object.Instantiate(Resources.Load<GameObject>("Salvage/World/TransportCart"),new Vector3(0,50,0),Quaternion.identity);
  var cargo=GameObject.CreatePrimitive(PrimitiveType.Cube);cargo.transform.position=new Vector3(0,51,0);cargo.transform.localScale=Vector3.one*.2f;
  var body=cargo.AddComponent<Rigidbody>();body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
  try {
   for(int i=0;i<100;i++)yield return new WaitForFixedUpdate();
   var floor=cart.transform.Find("TrayFloor")?.GetComponent<BoxCollider>();
   if (floor == null)
    floor=System.Array.Find(cart.GetComponentsInChildren<BoxCollider>(), box => box.name=="TrayFloor");
   Assert.That(floor,Is.Not.Null);
   Assert.That(cargo.GetComponent<Collider>().bounds.min.y,Is.EqualTo(floor.bounds.max.y).Within(.04f));
   Assert.That(Mathf.Abs(cargo.transform.position.x),Is.LessThan(.4f));
  }finally{Object.Destroy(cart);Object.Destroy(cargo);}
 }
}
