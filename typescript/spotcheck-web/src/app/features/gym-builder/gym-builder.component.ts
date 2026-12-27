import {
  Component,
  ElementRef,
  OnInit,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormField, form, max, min, minLength, required } from '@angular/forms/signals';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatChipsModule } from '@angular/material/chips';
import { MatDividerModule } from '@angular/material/divider';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatSelectModule } from '@angular/material/select';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { GymApiService } from '../../core/gym-api.service';
import {
  EQUIPMENT_CATALOG,
  EquipmentStatus,
  GymEquipmentRecord,
  GymRecord,
  GymVisibility,
  WeightUnit,
} from '../../core/gym.models';

type StatusFilter = 'all' | EquipmentStatus;

interface AddEquipmentModel {
  equipmentType: string;
  label: string;
  quantity: number;
  unit: WeightUnit;
  notes: string;
}

interface EditEquipmentModel {
  equipmentType: string;
  label: string;
  quantity: number;
  notes: string;
}

interface NewGymModel {
  name: string;
  visibility: GymVisibility;
  wifiSsid: string;
  geofenceRadiusMeters: number;
  notes: string;
}

@Component({
  selector: 'app-gym-builder',
  standalone: true,
  imports: [
    FormField,
    MatButtonModule,
    MatCardModule,
    MatChipsModule,
    MatDividerModule,
    MatFormFieldModule,
    MatIconModule,
    MatInputModule,
    MatSelectModule,
    MatSlideToggleModule,
    MatSnackBarModule,
    MatTooltipModule,
  ],
  templateUrl: './gym-builder.component.html',
  styleUrl: './gym-builder.component.css',
})
export class GymBuilderComponent implements OnInit {
  private readonly api = inject(GymApiService);
  private readonly snackBar = inject(MatSnackBar);

  private readonly newGymDialog = viewChild<ElementRef<HTMLDialogElement>>('newGymDialog');
  private readonly archiveGymDialog = viewChild<ElementRef<HTMLDialogElement>>('archiveGymDialog');

  private readonly catalog = EQUIPMENT_CATALOG;
  private readonly apiMode = this.api.mode;

  private readonly gyms = signal<GymRecord[]>([]);
  private readonly selectedGymId = signal<string | null>(null);
  private readonly equipment = signal<GymEquipmentRecord[]>([]);
  private readonly statusFilter = signal<StatusFilter>('all');
  private readonly loading = signal<boolean>(false);

  private readonly sortedGyms = computed(() =>
    [...this.gyms()].sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' })),
  );

  private readonly selectedGym = computed(() => {
    const id = this.selectedGymId();
    return this.gyms().find((g) => g.gymId === id) ?? null;
  });

  private readonly filteredEquipment = computed(() => {
    const filter = this.statusFilter();
    const list = this.equipment();
    const filtered = filter === 'all' ? list : list.filter((e) => e.status === filter);
    return [...filtered].sort((a, b) =>
      a.label.localeCompare(b.label, undefined, { sensitivity: 'base' }),
    );
  });

  private readonly availableCount = computed(
    () => this.equipment().filter((e) => e.status === 'available').length,
  );

  private readonly outOfOrderCount = computed(
    () => this.equipment().filter((e) => e.status === 'out_of_order').length,
  );

  // Signal Form: Quick-add equipment
  private readonly addEqModel = signal<AddEquipmentModel>({
    equipmentType: 'squat_rack',
    label: '',
    quantity: 1,
    unit: 'lb',
    notes: '',
  });
  private readonly addEqForm = form(this.addEqModel, (f) => {
    min(f.quantity, 1);
    max(f.quantity, 50);
  });

  // Signal Form: Inline edit equipment
  private readonly editingEquipmentId = signal<string | null>(null);
  private readonly editEqModel = signal<EditEquipmentModel>({
    equipmentType: 'squat_rack',
    label: '',
    quantity: 1,
    notes: '',
  });
  private readonly editEqForm = form(this.editEqModel, (f) => {
    required(f.label);
    min(f.quantity, 1);
    max(f.quantity, 50);
  });

  // Signal Form: Create New Gym modal
  private readonly newGymModel = signal<NewGymModel>({
    name: '',
    visibility: 'hub',
    wifiSsid: '',
    geofenceRadiusMeters: 150,
    notes: '',
  });
  private readonly newGymForm = form(this.newGymModel, (f) => {
    required(f.name);
    minLength(f.name, 2);
    min(f.geofenceRadiusMeters, 25);
    max(f.geofenceRadiusMeters, 1000);
  });

  async ngOnInit(): Promise<void> {
    await this.refreshGyms();
  }

  private async refreshGyms(): Promise<void> {
    this.loading.set(true);
    try {
      const list = await this.api.listGyms();
      this.gyms.set(list);
      const currentId = this.selectedGymId();
      const nextId =
        currentId && list.some((g) => g.gymId === currentId)
          ? currentId
          : (list[0]?.gymId ?? null);
      this.selectedGymId.set(nextId);
      if (nextId) {
        await this.loadEquipment(nextId);
      } else {
        this.equipment.set([]);
      }
    } finally {
      this.loading.set(false);
    }
  }

  private async selectGym(gymId: string): Promise<void> {
    this.selectedGymId.set(gymId);
    this.statusFilter.set('all');
    this.editingEquipmentId.set(null);
    await this.loadEquipment(gymId);
  }

  private async loadEquipment(gymId: string): Promise<void> {
    const items = await this.api.listEquipment(gymId);
    this.equipment.set(items);
  }

  private onAddEquipmentTypeSelected(slug: string): void {
    const match = this.catalog.find((c) => c.slug === slug);
    if (match) {
      this.addEqModel.update((m) => ({ ...m, unit: match.defaultUnit }));
    }
  }

  private async addEquipment(event: Event): Promise<void> {
    event.preventDefault();
    const gym = this.selectedGym();
    if (!gym) return;

    const m = this.addEqModel();
    const match = this.catalog.find((c) => c.slug === m.equipmentType);
    const label = m.label.trim() || match?.displayName || m.equipmentType;

    const duplicate = this.equipment().some(
      (e) =>
        e.equipmentType === m.equipmentType &&
        e.label.trim().toLowerCase() === label.toLowerCase(),
    );
    if (duplicate) {
      this.snackBar.open(
        `"${label}" is already in ${gym.name} — edit its Qty or enter a unique label.`,
        'Dismiss',
        { duration: 3500 },
      );
      return;
    }

    const rawNotes = m.notes.trim();
    const unitNote = `unit:${m.unit}`;
    const combinedNotes = rawNotes ? `${rawNotes} (${unitNote})` : unitNote;

    try {
      const created = await this.api.addEquipment(gym.gymId, {
        equipmentType: m.equipmentType,
        label,
        quantity: Math.max(1, Number(m.quantity) || 1),
        notes: combinedNotes,
      });

      this.equipment.update((list) => [...list, created]);
      this.addEqModel.update((cur) => ({ ...cur, label: '', quantity: 1, notes: '' }));
      this.snackBar.open(`Added "${created.label}" to ${gym.name}`, 'Dismiss', { duration: 2500 });
    } catch {
      this.snackBar.open('Could not add equipment. Check connection or sign in again.', 'Dismiss', {
        duration: 4000,
      });
    }
  }

  private async toggleEquipmentStatus(item: GymEquipmentRecord): Promise<void> {
    const nextStatus: EquipmentStatus =
      item.status === 'available' ? 'out_of_order' : 'available';
    await this.api.updateEquipmentStatus(item.gymId, item.equipmentId, nextStatus, item.notes);
    this.equipment.update((list) =>
      list.map((e) => (e.equipmentId === item.equipmentId ? { ...e, status: nextStatus } : e)),
    );
    const label = nextStatus === 'out_of_order' ? 'Out of Order' : 'Available';
    this.snackBar.open(`${item.label} marked ${label}`, 'Dismiss', { duration: 2500 });
  }

  private startEditEquipment(item: GymEquipmentRecord): void {
    this.editingEquipmentId.set(item.equipmentId);
    this.editEqModel.set({
      equipmentType: item.equipmentType,
      label: item.label,
      quantity: item.quantity,
      notes: item.notes ?? '',
    });
  }

  private cancelEditEquipment(): void {
    this.editingEquipmentId.set(null);
  }

  private async saveEditEquipment(event: Event, item: GymEquipmentRecord): Promise<void> {
    event.preventDefault();
    const m = this.editEqModel();
    const label = m.label.trim() || this.equipmentDisplayName(m.equipmentType);
    try {
      const updated = await this.api.updateEquipment(item.gymId, item.equipmentId, {
        equipmentType: m.equipmentType,
        label,
        quantity: Math.max(1, Number(m.quantity) || 1),
        notes: m.notes.trim() || null,
      });
      this.equipment.update((list) =>
        list.map((e) => (e.equipmentId === item.equipmentId ? updated : e)),
      );
      this.editingEquipmentId.set(null);
      this.snackBar.open(`Updated "${updated.label}"`, 'Dismiss', { duration: 2500 });
    } catch {
      this.snackBar.open('Could not update equipment. Check connection or sign in again.', 'Dismiss', {
        duration: 4000,
      });
    }
  }

  private async deleteEquipment(item: GymEquipmentRecord): Promise<void> {
    await this.api.deleteEquipment(item.gymId, item.equipmentId);
    this.equipment.update((list) => list.filter((e) => e.equipmentId !== item.equipmentId));
    if (this.editingEquipmentId() === item.equipmentId) {
      this.editingEquipmentId.set(null);
    }
    this.snackBar.open(`Removed "${item.label}"`, 'Dismiss', { duration: 2500 });
  }

  private openNewGymModal(): void {
    this.newGymModel.set({
      name: '',
      visibility: 'hub',
      wifiSsid: '',
      geofenceRadiusMeters: 150,
      notes: '',
    });
    this.newGymDialog()?.nativeElement.showModal();
  }

  private closeNewGymModal(): void {
    const dlg = this.newGymDialog()?.nativeElement;
    if (dlg) {
      dlg.returnValue = '';
      dlg.close();
    }
  }

  private openArchiveGymModal(): void {
    if (!this.selectedGym()) return;
    this.archiveGymDialog()?.nativeElement.showModal();
  }

  private closeArchiveGymModal(): void {
    const dlg = this.archiveGymDialog()?.nativeElement;
    if (dlg) {
      dlg.returnValue = '';
      dlg.close();
    }
  }

  private async confirmArchiveGym(): Promise<void> {
    const gym = this.selectedGym();
    if (!gym) return;

    await this.api.archiveGym(gym.gymId);
    this.closeArchiveGymModal();

    const remaining = this.gyms().filter((g) => g.gymId !== gym.gymId);
    this.gyms.set(remaining);
    const nextId = remaining[0]?.gymId ?? null;
    this.selectedGymId.set(nextId);
    if (nextId) {
      await this.loadEquipment(nextId);
    } else {
      this.equipment.set([]);
    }
    this.snackBar.open(`Archived "${gym.name}" (past workouts preserved)`, 'Dismiss', {
      duration: 3000,
    });
  }

  private async submitNewGym(event: Event): Promise<void> {
    event.preventDefault();
    const m = this.newGymModel();
    const name = m.name.trim();
    if (!name) return;

    try {
      const created = await this.api.createGym({
        name,
        visibility: m.visibility,
        wifiSsid: m.wifiSsid.trim() || null,
        geofenceRadiusMeters: Math.max(25, Number(m.geofenceRadiusMeters) || 150),
        notes: m.notes.trim() || null,
      });

      this.gyms.update((list) => [...list, created]);
      this.closeNewGymModal();
      await this.selectGym(created.gymId);
      this.snackBar.open(`Created gym "${created.name}"`, 'Dismiss', { duration: 2500 });
    } catch {
      this.snackBar.open('Could not create gym. Check connection or sign in again.', 'Dismiss', {
        duration: 4000,
      });
    }
  }

  private pinCurrentGps(): void {
    const gym = this.selectedGym();
    if (!gym) return;
    if (!('geolocation' in navigator)) {
      this.snackBar.open('Browser geolocation unavailable', 'Dismiss', { duration: 3000 });
      return;
    }

    navigator.geolocation.getCurrentPosition(
      async (pos) => {
        const lat = Number(pos.coords.latitude.toFixed(6));
        const lon = Number(pos.coords.longitude.toFixed(6));
        await this.api.pinLocation(gym.gymId, lat, lon, gym.geofenceRadiusMeters);
        this.gyms.update((list) =>
          list.map((g) => (g.gymId === gym.gymId ? { ...g, latitude: lat, longitude: lon } : g)),
        );
        this.snackBar.open(`Pinned GPS (${lat}, ${lon}) for ${gym.name}`, 'Dismiss', {
          duration: 3000,
        });
      },
      (err) => {
        this.snackBar.open(`Could not read GPS: ${err.message}`, 'Dismiss', { duration: 3500 });
      },
      { enableHighAccuracy: true, timeout: 10000 },
    );
  }

  private equipmentDisplayName(slug: string): string {
    return this.catalog.find((c) => c.slug === slug)?.displayName ?? slug;
  }
}
