// Tarkov Unity (x, y, z) <-> Leaflet CRS.Simple coordinate transformation
// Verified against the-hideout/tarkov-dev maps-meta.json (transform, coordinateRotation, bounds)

export function applyRotation(x, z, rotationDeg = 0) {
  const r = (((rotationDeg || 0) % 360) + 360) % 360;
  if (r === 0) return { x, z };
  if (r === 90) return { x: -z, z: x };
  if (r === 180) return { x: -x, z: -z };
  if (r === 270) return { x: z, z: -x };
  const rad = (r * Math.PI) / 180;
  return {
    x: x * Math.cos(rad) - z * Math.sin(rad),
    z: x * Math.sin(rad) + z * Math.cos(rad),
  };
}

/**
 * Returns Leaflet [lat, lng] in custom CRS.Simple matching tarkov.dev raster tiles & SVGs.
 * In EFT: x = East/West, z = North/South, y = Height (elevation).
 * Note: tarkov.dev bounds are [[x1, z1], [x2, z2]] in EFT world coordinates.
 */
export function worldToLatLng(x, z, mapMeta) {
  const rot = mapMeta?.coordinateRotation ?? 0;
  const r = applyRotation(x, z, rot);
  return L.latLng(r.z, r.x);
}

export function createMapCRS(mapMeta) {
  const tr = mapMeta?.transform || [0.25, 128, 0.25, 128];
  const [a, b, c, d] = tr;
  // In Leaflet L.CRS.Simple, tile pixel X = scale*(a*lng + b), Y = scale*(-c*lat + d)
  return L.extend({}, L.CRS.Simple, {
    transformation: new L.Transformation(a, b, -c, d),
  });
}

export function getLatLngBounds(boundsArr, mapMeta) {
  if (!Array.isArray(boundsArr) || boundsArr.length < 2) {
    return L.latLngBounds([-500, -500], [500, 500]);
  }
  const p1 = worldToLatLng(boundsArr[0][0], boundsArr[0][1], mapMeta);
  const p2 = worldToLatLng(boundsArr[1][0], boundsArr[1][1], mapMeta);
  return L.latLngBounds(p1, p2);
}

/**
 * Computes screen-space heading angle (degrees, 0 = right, 90 = down)
 * for a player at (x, z) looking along Unity forward vector (fx, fz).
 * Uses dual projection so map rotations (90/180/270) never break cone orientation.
 */
export function computeScreenHeadingDeg(leafletMap, x, z, fx, fz, mapMeta) {
  const p0 = leafletMap.latLngToLayerPoint(worldToLatLng(x, z, mapMeta));
  const p1 = leafletMap.latLngToLayerPoint(worldToLatLng(x + fx * 15, z + fz * 15, mapMeta));
  return (Math.atan2(p1.y - p0.y, p1.x - p0.x) * 180) / Math.PI;
}

/**
 * Determines which floor/layer matches Unity (x, y, z) using effectiveLayers (if provided)
 * or mapMeta.layers heightRange & extents.
 * Resolves overlapping Icebreaker decks (Fuel Pumps (-2) takes priority over Engine Room (-3) at y >= 5.7)
 * and prefers narrower height ranges when multiple layers overlap.
 */
export function detectFloorByPos(x, y, z, mapMeta, effectiveLayers = null) {
  const layers = Array.isArray(effectiveLayers) && effectiveLayers.length > 0
    ? effectiveLayers
    : (Array.isArray(mapMeta?.layers) ? mapMeta.layers : []);
  if (!mapMeta || layers.length === 0) return null;

  let bestMatch = null;
  let bestSpan = Infinity;

  for (const layer of layers) {
    if (!Array.isArray(layer?.extents)) continue;
    for (const ext of layer.extents) {
      const h = ext.height;
      let inHeight = true;
      let span = Infinity;
      if (Array.isArray(h) && h.length === 2) {
        inHeight = y >= h[0] && y <= h[1];
        span = Math.abs(h[1] - h[0]);
      }
      if (!inHeight) continue;

      let inBounds = true;
      let hasBounds = false;
      if (Array.isArray(ext.bounds) && ext.bounds.length > 0) {
        hasBounds = true;
        inBounds = ext.bounds.some((b) => {
          if (!Array.isArray(b) || b.length < 2) return false;
          const minX = Math.min(b[0][0], b[1][0]);
          const maxX = Math.max(b[0][0], b[1][0]);
          const minZ = Math.min(b[0][1], b[1][1]);
          const maxZ = Math.max(b[0][1], b[1][1]);
          return x >= minX && x <= maxX && z >= minZ && z <= maxZ;
        });
      }
      if (!inBounds) continue;

      // Explicit Icebreaker overlap rule: Fuel Pumps (-2) wins over Engine Room (-3) when y >= 5.7
      if (layer.name === 'Fuel Pumps (-2)' && y >= 5.7) {
        return layer.name;
      }

      // Prefer bounded extents and narrower vertical ranges
      const effectiveSpan = hasBounds ? span * 0.25 : span;
      if (effectiveSpan < bestSpan) {
        bestSpan = effectiveSpan;
        bestMatch = layer.name;
      }
    }
  }

  if (bestMatch) return bestMatch;

  // Fallback to base layer label
  return mapMeta.layerLabel || 'Основной';
}

export function distanceMeters(x1, z1, x2, z2) {
  return Math.hypot(x2 - x1, z2 - z1);
}
