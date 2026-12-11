// Loads the shipped GLB the way the client does and checks the contract:
// named parts, wheel origins on their axles, upright stance, triangle budget.
import fs from 'node:fs'
import * as THREE from 'three'
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js'

const file = process.argv[2] ?? 'examples/cars/trueno/trueno.glb'
const buf = fs.readFileSync(file)
const ab = buf.buffer.slice(buf.byteOffset, buf.byteOffset + buf.byteLength)
const loader = new GLTFLoader()
const gltf = await new Promise((res, rej) => loader.parse(ab, '', res, rej))
const root = gltf.scene

const parts = []
root.traverse((o) => {
  if (!o.isMesh) return
  const box = new THREE.Box3().setFromObject(o)
  parts.push({ name: o.name, box, tris: o.geometry.index ? o.geometry.index.count / 3 : o.geometry.attributes.position.count / 3 })
})

let tris = 0
for (const p of parts) tris += p.tris
const whole = new THREE.Box3().setFromObject(root)
const size = new THREE.Vector3()
whole.getSize(size)

console.log('nodes:', parts.map((p) => p.name).join(', '))
for (const p of parts.filter((p) => /wheel/i.test(p.name))) {
  const c = new THREE.Vector3()
  p.box.getCenter(c)
  const world = new THREE.Vector3()
  p.name && root.getObjectByName(p.name)?.getWorldPosition(world)
  console.log(
    `${p.name}: origin (${world.x.toFixed(3)}, ${world.y.toFixed(3)}, ${world.z.toFixed(3)})`,
    `mesh centre (${c.x.toFixed(3)}, ${c.y.toFixed(3)}, ${c.z.toFixed(3)})`,
    `r=${(p.box.max.z - p.box.min.z).toFixed(3)}`
  )
}
console.log('bounds:', `${size.x.toFixed(2)} x ${size.y.toFixed(2)} x ${size.z.toFixed(2)} m`)
console.log('min y:', whole.min.y.toFixed(4), 'triangles:', Math.round(tris), 'size:', (buf.length / 1024).toFixed(0), 'KB')
