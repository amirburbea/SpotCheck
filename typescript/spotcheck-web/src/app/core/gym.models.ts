export type GymVisibility = 'hub' | 'private';
export type EquipmentStatus = 'available' | 'out_of_order';
export type WeightUnit = 'lb' | 'kg';

export interface GymRecord {
  gymId: string;
  name: string;
  visibility: GymVisibility;
  wifiSsid: string | null;
  latitude: number | null;
  longitude: number | null;
  geofenceRadiusMeters: number;
  notes: string | null;
}

export interface GymEquipmentRecord {
  equipmentId: string;
  gymId: string;
  equipmentType: string;
  label: string;
  quantity: number;
  status: EquipmentStatus;
  notes: string | null;
}

export interface CreateGymRequest {
  name: string;
  visibility: GymVisibility;
  wifiSsid?: string | null;
  latitude?: number | null;
  longitude?: number | null;
  geofenceRadiusMeters: number;
  notes?: string | null;
}

export interface AddEquipmentRequest {
  equipmentType: string;
  label: string;
  quantity: number;
  notes?: string | null;
}

export interface EquipmentTypeOption {
  slug: string;
  displayName: string;
  defaultUnit: WeightUnit;
  category: 'Free Weights' | 'Racks & Benches' | 'Machines' | 'Cardio & Floor';
}

export const EQUIPMENT_CATALOG: readonly EquipmentTypeOption[] = [
  { slug: 'bench', displayName: 'Adjustable / Flat Bench', defaultUnit: 'lb', category: 'Racks & Benches' },
  { slug: 'cable_machine', displayName: 'Cable Tower / Functional Trainer', defaultUnit: 'lb', category: 'Machines' },
  { slug: 'dumbbells', displayName: 'Dumbbell Rack', defaultUnit: 'lb', category: 'Free Weights' },
  { slug: 'floor_mat', displayName: 'Floor / Mobility Mat', defaultUnit: 'lb', category: 'Cardio & Floor' },
  { slug: 'kettlebells', displayName: 'Kettlebells', defaultUnit: 'kg', category: 'Free Weights' },
  { slug: 'lat_pulldown', displayName: 'Lat Pulldown', defaultUnit: 'lb', category: 'Machines' },
  { slug: 'leg_press', displayName: 'Leg Press', defaultUnit: 'lb', category: 'Machines' },
  { slug: 'barbell', displayName: 'Olympic Barbell', defaultUnit: 'lb', category: 'Free Weights' },
  { slug: 'pullup_bar', displayName: 'Pull-Up / Dip Station', defaultUnit: 'lb', category: 'Racks & Benches' },
  { slug: 'rowing_machine', displayName: 'Rowing Machine (Erg)', defaultUnit: 'kg', category: 'Cardio & Floor' },
  { slug: 'squat_rack', displayName: 'Squat Rack / Power Cage', defaultUnit: 'lb', category: 'Racks & Benches' },
  { slug: 'treadmill', displayName: 'Treadmill', defaultUnit: 'lb', category: 'Cardio & Floor' },
];
