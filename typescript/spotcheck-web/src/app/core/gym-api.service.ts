import { HttpClient, HttpHeaders } from '@angular/common/http';
import { Injectable, WritableSignal, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { LocalAuthTokenService } from './auth-token.service';
import {
  AddEquipmentRequest,
  CreateGymRequest,
  EquipmentStatus,
  GymEquipmentRecord,
  GymRecord,
} from './gym.models';

export type ApiConnectionMode = 'live' | 'preview';

/**
 * Decoupled REST client for SpotCheck.Brain's /api/gyms endpoints.
 * Falls back cleanly to an in-memory local preview dataset when the Brain server
 * is not reachable, so the Gym Builder UI can be explored and edited offline.
 */
@Injectable({ providedIn: 'root' })
export class GymApiService {
  private readonly http = inject(HttpClient);
  private readonly auth = inject(LocalAuthTokenService);

  readonly mode: WritableSignal<ApiConnectionMode> = signal<ApiConnectionMode>('live');

  private readonly previewGyms: GymRecord[] = [
    {
      gymId: '11111111-1111-1111-1111-111111111111',
      name: 'One Rincon Gym',
      visibility: 'hub',
      wifiSsid: 'OneRincon-Resident',
      latitude: 37.7859,
      longitude: -122.3921,
      geofenceRadiusMeters: 150,
      notes: 'Shared residential gym — kettlebells in kg, barbells & dumbbells in lb.',
    },
    {
      gymId: '22222222-2222-2222-2222-222222222222',
      name: 'Home Garage',
      visibility: 'private',
      wifiSsid: 'HomeWiFi-5G',
      latitude: null,
      longitude: null,
      geofenceRadiusMeters: 100,
      notes: 'Foldable squat rack + adjustable dumbbells.',
    },
  ];

  private readonly previewEquipment = new Map<string, GymEquipmentRecord[]>([
    [
      '11111111-1111-1111-1111-111111111111',
      [
        {
          equipmentId: 'e1000000-0000-0000-0000-000000000001',
          gymId: '11111111-1111-1111-1111-111111111111',
          equipmentType: 'squat_rack',
          label: 'Power Rack #1',
          quantity: 1,
          status: 'available',
          notes: 'lb plates (45/25/10/5/2.5)',
        },
        {
          equipmentId: 'e1000000-0000-0000-0000-000000000002',
          gymId: '11111111-1111-1111-1111-111111111111',
          equipmentType: 'kettlebells',
          label: 'Competition Kettlebells (8–32 kg)',
          quantity: 1,
          status: 'available',
          notes: 'kg increments',
        },
        {
          equipmentId: 'e1000000-0000-0000-0000-000000000003',
          gymId: '11111111-1111-1111-1111-111111111111',
          equipmentType: 'cable_machine',
          label: 'Dual Adjustable Pulley',
          quantity: 1,
          status: 'available',
          notes: 'lb stack',
        },
      ],
    ],
    [
      '22222222-2222-2222-2222-222222222222',
      [
        {
          equipmentId: 'e2000000-0000-0000-0000-000000000001',
          gymId: '22222222-2222-2222-2222-222222222222',
          equipmentType: 'dumbbells',
          label: 'Adjustable Dumbbells (5–52.5 lb)',
          quantity: 1,
          status: 'available',
          notes: 'lb',
        },
      ],
    ],
  ]);

  private headers(): HttpHeaders {
    const token = this.auth.getBearerToken();
    return token ? new HttpHeaders({ Authorization: `Bearer ${token}` }) : new HttpHeaders();
  }

  async listGyms(): Promise<GymRecord[]> {
    try {
      const result = await firstValueFrom(
        this.http.get<GymRecord[]>('/api/gyms', { headers: this.headers() }),
      );
      this.mode.set('live');
      return result;
    } catch {
      this.mode.set('preview');
      return structuredClone(this.previewGyms);
    }
  }

  async createGym(req: CreateGymRequest): Promise<GymRecord> {
    if (this.mode() === 'live') {
      try {
        return await firstValueFrom(
          this.http.post<GymRecord>('/api/gyms', req, { headers: this.headers() }),
        );
      } catch {
        this.mode.set('preview');
      }
    }

    const created: GymRecord = {
      gymId: crypto.randomUUID(),
      name: req.name.trim(),
      visibility: req.visibility,
      wifiSsid: req.wifiSsid?.trim() || null,
      latitude: req.latitude ?? null,
      longitude: req.longitude ?? null,
      geofenceRadiusMeters: req.geofenceRadiusMeters || 150,
      notes: req.notes?.trim() || null,
    };
    this.previewGyms.push(created);
    this.previewEquipment.set(created.gymId, []);
    return structuredClone(created);
  }

  async pinLocation(gymId: string, latitude: number, longitude: number, geofenceRadiusMeters?: number): Promise<void> {
    if (this.mode() === 'live') {
      try {
        await firstValueFrom(
          this.http.patch<void>(
            `/api/gyms/${gymId}/location`,
            { latitude, longitude, geofenceRadiusMeters },
            { headers: this.headers() },
          ),
        );
        return;
      } catch {
        this.mode.set('preview');
      }
    }

    const target = this.previewGyms.find((g) => g.gymId === gymId);
    if (target) {
      target.latitude = latitude;
      target.longitude = longitude;
      if (geofenceRadiusMeters !== undefined) {
        target.geofenceRadiusMeters = geofenceRadiusMeters;
      }
    }
  }

  async archiveGym(gymId: string): Promise<void> {
    if (this.mode() === 'live') {
      try {
        await firstValueFrom(
          this.http.delete<void>(`/api/gyms/${gymId}`, { headers: this.headers() }),
        );
        return;
      } catch {
        this.mode.set('preview');
      }
    }

    const idx = this.previewGyms.findIndex((g) => g.gymId === gymId);
    if (idx >= 0) {
      this.previewGyms.splice(idx, 1);
    }
  }

  async listEquipment(gymId: string): Promise<GymEquipmentRecord[]> {
    if (this.mode() === 'live') {
      try {
        return await firstValueFrom(
          this.http.get<GymEquipmentRecord[]>(`/api/gyms/${gymId}/equipment`, {
            headers: this.headers(),
          }),
        );
      } catch {
        this.mode.set('preview');
      }
    }

    return structuredClone(this.previewEquipment.get(gymId) ?? []);
  }

  async addEquipment(gymId: string, req: AddEquipmentRequest): Promise<GymEquipmentRecord> {
    if (this.mode() === 'live') {
      try {
        return await firstValueFrom(
          this.http.post<GymEquipmentRecord>(`/api/gyms/${gymId}/equipment`, req, {
            headers: this.headers(),
          }),
        );
      } catch {
        this.mode.set('preview');
      }
    }

    const created: GymEquipmentRecord = {
      equipmentId: crypto.randomUUID(),
      gymId,
      equipmentType: req.equipmentType,
      label: req.label.trim(),
      quantity: Math.max(1, req.quantity),
      status: 'available',
      notes: req.notes?.trim() || null,
    };
    const list = this.previewEquipment.get(gymId) ?? [];
    list.push(created);
    this.previewEquipment.set(gymId, list);
    return structuredClone(created);
  }

  async updateEquipmentStatus(
    gymId: string,
    equipmentId: string,
    status: EquipmentStatus,
    notes?: string | null,
  ): Promise<void> {
    if (this.mode() === 'live') {
      try {
        await firstValueFrom(
          this.http.patch<void>(
            `/api/gyms/${gymId}/equipment/${equipmentId}/status`,
            { status, notes },
            { headers: this.headers() },
          ),
        );
        return;
      } catch {
        this.mode.set('preview');
      }
    }

    const item = (this.previewEquipment.get(gymId) ?? []).find((e) => e.equipmentId === equipmentId);
    if (item) {
      item.status = status;
      if (notes !== undefined) {
        item.notes = notes;
      }
    }
  }

  async updateEquipment(
    gymId: string,
    equipmentId: string,
    req: AddEquipmentRequest,
  ): Promise<GymEquipmentRecord> {
    if (this.mode() === 'live') {
      try {
        return await firstValueFrom(
          this.http.put<GymEquipmentRecord>(
            `/api/gyms/${gymId}/equipment/${equipmentId}`,
            req,
            { headers: this.headers() },
          ),
        );
      } catch {
        this.mode.set('preview');
      }
    }

    const list = this.previewEquipment.get(gymId) ?? [];
    const target = list.find((e) => e.equipmentId === equipmentId);
    if (!target) {
      throw new Error('Equipment not found');
    }
    target.equipmentType = req.equipmentType;
    target.label = req.label.trim();
    target.quantity = Math.max(1, req.quantity);
    target.notes = req.notes?.trim() || null;
    return structuredClone(target);
  }

  async deleteEquipment(gymId: string, equipmentId: string): Promise<void> {
    if (this.mode() === 'live') {
      try {
        await firstValueFrom(
          this.http.delete<void>(`/api/gyms/${gymId}/equipment/${equipmentId}`, {
            headers: this.headers(),
          }),
        );
        return;
      } catch {
        this.mode.set('preview');
      }
    }

    const list = this.previewEquipment.get(gymId) ?? [];
    this.previewEquipment.set(
      gymId,
      list.filter((e) => e.equipmentId !== equipmentId),
    );
  }
}
