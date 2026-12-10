import { StorageLocation, StorageLocationLevel } from '../../api/types';

export interface FlattenedLocation {
  id: string;
  code: string;
  level: StorageLocationLevel;
  parentId: string | null;
  description: string | null;
  path: string;
}

export function flattenLocations(
  nodes: StorageLocation[],
  parentPath = '',
): FlattenedLocation[] {
  const result: FlattenedLocation[] = [];
  for (const node of nodes) {
    const path = parentPath ? `${parentPath} / ${node.code}` : node.code;
    result.push({
      id: node.id,
      code: node.code,
      level: node.level,
      parentId: node.parentId,
      description: node.description,
      path,
    });
    if (node.children.length > 0) {
      result.push(...flattenLocations(node.children, path));
    }
  }
  return result;
}

export function findLocationNode(
  nodes: StorageLocation[],
  locationId: string | null,
): StorageLocation | null {
  if (!locationId) {
    return null;
  }
  for (const node of nodes) {
    if (node.id === locationId) {
      return node;
    }
    const found = findLocationNode(node.children, locationId);
    if (found) {
      return found;
    }
  }
  return null;
}
