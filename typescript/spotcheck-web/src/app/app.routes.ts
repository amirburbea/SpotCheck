import { Routes } from '@angular/router';
import { GymBuilderComponent } from './features/gym-builder/gym-builder.component';
import { ProfileGoalsComponent } from './features/profile-goals/profile-goals.component';

export const routes: Routes = [
  { path: '', redirectTo: 'gyms', pathMatch: 'full' },
  { path: 'gyms', component: GymBuilderComponent },
  { path: 'profile', component: ProfileGoalsComponent },
  { path: '**', redirectTo: 'gyms' },
];
