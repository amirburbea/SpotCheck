import {
  Component,
  ElementRef,
  OnInit,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatChipsModule } from '@angular/material/chips';
import { MatDividerModule } from '@angular/material/divider';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatIconModule } from '@angular/material/icon';
import { MatInputModule } from '@angular/material/input';
import { MatMenuModule } from '@angular/material/menu';
import { MatSelectModule } from '@angular/material/select';
import { MatSlideToggleModule } from '@angular/material/slide-toggle';
import { MatSnackBar, MatSnackBarModule } from '@angular/material/snack-bar';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { LocalAuthTokenService } from '../../core/auth-token.service';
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
type ColorSchemePref = 'system' | 'light' | 'dark';

@Component({
  selector: 'app-gym-builder',
  standalone: true,
  imports: [
    FormsModule,
    MatButtonModule,
    MatCardModule,
    MatChipsModule,
    MatDividerModule,
    MatFormFieldModule,
    MatIconModule,
    MatInputModule,
    MatMenuModule,
    MatSelectModule,
    MatSlideToggleModule,
    MatSnackBarModule,
    MatToolbarModule,
    MatTooltipModule,
  ],
  templateUrl: './gym-builder.component.html',
  styleUrl: './gym-builder.component.css',
})
export class GymBuilderComponent implements OnInit {
  private readonly api = inject(GymApiService);
  private readonly auth = inject(LocalAuthTokenService);
  private readonly snackBar = inject(MatSnackBar);

  private readonly newGymDialog = viewChild<ElementRef<HTMLDialogElement>>('newGymDialog');
  private readonly archiveGymDialog = viewChild<ElementRef<HTMLDialogElement>>('archiveGymDialog');

  readonly catalog = EQUIPMENT_CATALOG;
  readonly apiMode = this.api.mode;
  readonly colorScheme = signal<ColorSchemePref>('system');

  readonly gyms = signal<GymRecord[]>([]);
  readonly selectedGymId = signal<string | null>(null);
  readonly equipment = signal<GymEquipmentRecord[]>([]);
  readonly statusFilter = signal<StatusFilter>('all');
  readonly loading = signal<boolean>(false);

  readonly sortedGyms = computed(() =>
    [...this.gyms()].sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' })),
  );

  readonly selectedGym = computed(() => {
    const id = this.selectedGymId();
    return this.gyms().find((g) => g.gymId === id) ?? null;
  });

  readonly filteredEquipment = computed(() => {
    const filter = this.statusFilter();
    const list = this.equipment();
    const filtered = filter === 'all' ? list : list.filter((e) => e.status === filter);
    return [...filtered].sort((a, b) =>
      a.label.localeCompare(b.label, undefined, { sensitivity: 'base' }),
    );
  });

  readonly availableCount = computed(
    () => this.equipment().filter((e) => e.status === 'available').length,
  );

  readonly outOfOrderCount = computed(
    () => this.equipment().filter((e) => e.status === 'out_of_order').length,
  );

  // Quick-add equipment form state
  protected eqType = signal<string>('squat_rack');
  protected eqLabel = signal<string>('');
  protected eqQuantity = signal<number>(1);
  protected eqUnit = signal<WeightUnit>('lb');
  protected eqNotes = signal<string>('');

  // Inline edit equipment state
  protected editingEquipmentId = signal<string | null>(null);
  protected editEqType = signal<string>('squat_rack');
  protected editEqLabel = signal<string>('');
  protected editEqQuantity = signal<number>(1);
  protected editEqNotes = signal<string>('');

  // Create Gym modal form state
  protected newGymName = signal<string>('');
  protected newGymVisibility = signal<GymVisibility>('hub');
  protected newGymWifiSsid = signal<string>('');
  protected newGymRadius = signal<number>(150);
  protected newGymNotes = signal<string>('');

  // Dev token quick-edit
  protected readonly bearerToken = this.auth.bearerToken;

  async ngOnInit(): Promise<void> {
    this.restoreColorScheme();
    await this.refreshGyms();
  }

  setColorScheme(pref: ColorSchemePref): void {
    this.applyColorScheme(pref);
  }

  colorSchemeIcon(): string {
    switch (this.colorScheme()) {
      case 'light':
        return 'light_mode';
      case 'dark':
        return 'dark_mode';
      default:
        return 'contrast';
    }
  }

  colorSchemeLabel(): string {
    switch (this.colorScheme()) {
      case 'light':
        return 'Light';
      case 'dark':
        return 'Dark';
      default:
        return 'System';
    }
  }

  private applyColorScheme(pref: ColorSchemePref): void {
    this.colorScheme.set(pref);
    document.documentElement.style.colorScheme = pref === 'system' ? 'light dark' : pref;
    try {
      globalThis.localStorage?.setItem('spotcheck_color_scheme', pref);
    } catch {
      // Ignore storage restrictions
    }
  }

  private restoreColorScheme(): void {
    try {
      const saved = globalThis.localStorage?.getItem('spotcheck_color_scheme');
      if (saved === 'light' || saved === 'dark' || saved === 'system') {
        this.applyColorScheme(saved);
        return;
      }
    } catch {
      // Ignore storage restrictions
    }
    this.applyColorScheme('system');
  }

  async refreshGyms(): Promise<void> {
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

  async selectGym(gymId: string): Promise<void> {
    this.selectedGymId.set(gymId);
    this.statusFilter.set('all');
    this.editingEquipmentId.set(null);
    await this.loadEquipment(gymId);
  }

  private async loadEquipment(gymId: string): Promise<void> {
    const items = await this.api.listEquipment(gymId);
    this.equipment.set(items);
  }

  onEquipmentTypeChange(slug: string): void {
    this.eqType.set(slug);
    const match = this.catalog.find((c) => c.slug === slug);
    if (match) {
      this.eqUnit.set(match.defaultUnit);
    }
  }

  async addEquipment(): Promise<void> {
    const gym = this.selectedGym();
    if (!gym) return;

    const match = this.catalog.find((c) => c.slug === this.eqType());
    const label = this.eqLabel().trim() || match?.displayName || this.eqType();
    const rawNotes = this.eqNotes().trim();
    const unitNote = `unit:${this.eqUnit()}`;
    const combinedNotes = rawNotes ? `${rawNotes} (${unitNote})` : unitNote;

    const created = await this.api.addEquipment(gym.gymId, {
      equipmentType: this.eqType(),
      label,
      quantity: Math.max(1, Number(this.eqQuantity()) || 1),
      notes: combinedNotes,
    });

    this.equipment.update((list) => [...list, created]);
    this.eqLabel.set('');
    this.eqQuantity.set(1);
    this.eqNotes.set('');
    this.snackBar.open(`Added "${created.label}" to ${gym.name}`, 'Dismiss', { duration: 2500 });
  }

  async toggleEquipmentStatus(item: GymEquipmentRecord): Promise<void> {
    const nextStatus: EquipmentStatus =
      item.status === 'available' ? 'out_of_order' : 'available';
    await this.api.updateEquipmentStatus(item.gymId, item.equipmentId, nextStatus, item.notes);
    this.equipment.update((list) =>
      list.map((e) => (e.equipmentId === item.equipmentId ? { ...e, status: nextStatus } : e)),
    );
    const label = nextStatus === 'out_of_order' ? 'Out of Order' : 'Available';
    this.snackBar.open(`${item.label} marked ${label}`, 'Dismiss', { duration: 2500 });
  }

  startEditEquipment(item: GymEquipmentRecord): void {
    this.editingEquipmentId.set(item.equipmentId);
    this.editEqType.set(item.equipmentType);
    this.editEqLabel.set(item.label);
    this.editEqQuantity.set(item.quantity);
    this.editEqNotes.set(item.notes ?? '');
  }

  cancelEditEquipment(): void {
    this.editingEquipmentId.set(null);
  }

  async saveEditEquipment(item: GymEquipmentRecord): Promise<void> {
    const label = this.editEqLabel().trim() || this.equipmentDisplayName(this.editEqType());
    const updated = await this.api.updateEquipment(item.gymId, item.equipmentId, {
      equipmentType: this.editEqType(),
      label,
      quantity: Math.max(1, Number(this.editEqQuantity()) || 1),
      notes: this.editEqNotes().trim() || null,
    });
    this.equipment.update((list) =>
      list.map((e) => (e.equipmentId === item.equipmentId ? updated : e)),
    );
    this.editingEquipmentId.set(null);
    this.snackBar.open(`Updated "${updated.label}"`, 'Dismiss', { duration: 2500 });
  }

  async deleteEquipment(item: GymEquipmentRecord): Promise<void> {
    await this.api.deleteEquipment(item.gymId, item.equipmentId);
    this.equipment.update((list) => list.filter((e) => e.equipmentId !== item.equipmentId));
    if (this.editingEquipmentId() === item.equipmentId) {
      this.editingEquipmentId.set(null);
    }
    this.snackBar.open(`Removed "${item.label}"`, 'Dismiss', { duration: 2500 });
  }

  openNewGymModal(): void {
    this.newGymName.set('');
    this.newGymVisibility.set('hub');
    this.newGymWifiSsid.set('');
    this.newGymRadius.set(150);
    this.newGymNotes.set('');
    this.newGymDialog()?.nativeElement.showModal();
  }

  closeNewGymModal(): void {
    const dlg = this.newGymDialog()?.nativeElement;
    if (dlg) {
      dlg.returnValue = '';
      dlg.close();
    }
  }

  openArchiveGymModal(): void {
    if (!this.selectedGym()) return;
    this.archiveGymDialog()?.nativeElement.showModal();
  }

  closeArchiveGymModal(): void {
    const dlg = this.archiveGymDialog()?.nativeElement;
    if (dlg) {
      dlg.returnValue = '';
      dlg.close();
    }
  }

  async confirmArchiveGym(): Promise<void> {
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

  async submitNewGym(): Promise<void> {
    const name = this.newGymName().trim();
    if (!name) return;

    const created = await this.api.createGym({
      name,
      visibility: this.newGymVisibility(),
      wifiSsid: this.newGymWifiSsid().trim() || null,
      geofenceRadiusMeters: Math.max(25, Number(this.newGymRadius()) || 150),
      notes: this.newGymNotes().trim() || null,
    });

    this.gyms.update((list) => [...list, created]);
    this.closeNewGymModal();
    await this.selectGym(created.gymId);
    this.snackBar.open(`Created gym "${created.name}"`, 'Dismiss', { duration: 2500 });
  }

  pinCurrentGps(): void {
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

  equipmentDisplayName(slug: string): string {
    return this.catalog.find((c) => c.slug === slug)?.displayName ?? slug;
  }
}
