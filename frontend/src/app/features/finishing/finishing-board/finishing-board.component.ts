import { Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { finalize } from 'rxjs';
import { PermissionsService } from '../../../core/auth/permissions.service';
import {
  FinishingHistoryEntry,
  FinishingService,
  FinishingStage,
  KanbanJob,
} from '../finishing.service';

interface KanbanColumn {
  stage: FinishingStage;
  nextStage: FinishingStage | null;
  nextLabel: string;
  title: string;
  subtitle: string;
}

@Component({
  selector: 'app-finishing-board',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink],
  templateUrl: './finishing-board.component.html',
  styleUrl: './finishing-board.component.scss',
})
export class FinishingBoardComponent implements OnInit {
  private readonly finishingService = inject(FinishingService);
  private readonly destroyRef = inject(DestroyRef);
  readonly permissions = inject(PermissionsService);

  readonly jobs = signal<KanbanJob[]>([]);
  readonly searchQuery = signal('');
  readonly loading = signal(false);
  readonly busyJobId = signal<number | null>(null);
  readonly errorMsg = signal('');
  readonly statusMsg = signal('');

  readonly selectedJobForDelivery = signal<KanbanJob | null>(null);
  readonly selectedHistoryJob = signal<KanbanJob | null>(null);
  readonly historyEntries = signal<FinishingHistoryEntry[]>([]);
  readonly historyLoading = signal(false);

  readonly columns: KanbanColumn[] = [
    {
      stage: 'TIMBER_CUTTING_FRAMEWORK',
      nextStage: 'CUSHIONING_UPHOLSTERY',
      nextLabel: 'Start Cushioning →',
      title: 'Ready for Finishing',
      subtitle: 'Stage 2 Passed Framing',
    },
    {
      stage: 'CUSHIONING_UPHOLSTERY',
      nextStage: 'SANDING_SPRAY_POLISHING',
      nextLabel: 'Send to Spray Polish →',
      title: 'Stage 3: Cushioning',
      subtitle: 'Springs, Foam & Upholstery',
    },
    {
      stage: 'SANDING_SPRAY_POLISHING',
      nextStage: 'QUALITY_INSPECTION',
      nextLabel: 'Send to Quality Audit →',
      title: 'Stage 4: Spray Polish',
      subtitle: 'Sanding, Sealer & Lacquer',
    },
    {
      stage: 'QUALITY_INSPECTION',
      nextStage: null,
      nextLabel: '',
      title: 'Stage 5: Quality Audit',
      subtitle: 'Pass / Fail & Delivery',
    },
    {
      stage: 'DELIVERY',
      nextStage: null,
      nextLabel: '',
      title: 'Stage 6: Delivered',
      subtitle: 'Doorstep Handover',
    },
  ];

  readonly filteredJobs = computed(() => {
    const query = this.searchQuery().trim().toLowerCase();
    if (!query) return this.jobs();
    return this.jobs().filter(
      (j) =>
        j.jobTicketNo.toLowerCase().includes(query) ||
        j.furnitureType.toLowerCase().includes(query) ||
        j.timberType.toLowerCase().includes(query) ||
        j.customerName.toLowerCase().includes(query),
    );
  });

  readonly kpiSummary = computed(() => {
    const all = this.jobs();
    return {
      total: all.length,
      ready: all.filter((j) => j.currentStage === 'TIMBER_CUTTING_FRAMEWORK').length,
      inFinishing: all.filter(
        (j) => j.currentStage === 'CUSHIONING_UPHOLSTERY' || j.currentStage === 'SANDING_SPRAY_POLISHING',
      ).length,
      qcPending: all.filter((j) => j.currentStage === 'QUALITY_INSPECTION').length,
      delivered: all.filter((j) => j.currentStage === 'DELIVERY').length,
    };
  });

  deliveryForm = {
    customerAddress: '',
    customerPhone: '',
    scheduledDate: new Date().toISOString().split('T')[0],
    driverName: '',
    lorryNumber: '',
    balanceDue: 0,
  };

  ngOnInit(): void {
    this.permissions.refresh().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({ error: () => {} });
    this.loadBoard();
  }

  loadBoard(): void {
    this.loading.set(true);
    this.finishingService
      .getKanban()
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.loading.set(false)),
      )
      .subscribe({
        next: (data) => this.jobs.set(data),
        error: (err) => this.errorMsg.set(this.extractError(err, 'Failed to load workshop finishing board.')),
      });
  }

  jobsInStage(stage: FinishingStage): KanbanJob[] {
    return this.filteredJobs().filter((j) => j.currentStage === stage);
  }

  moveNext(job: KanbanJob, targetStage: FinishingStage | null): void {
    if (!targetStage) return;
    this.clearMessages();
    this.busyJobId.set(job.jobId);

    this.finishingService
      .advanceStage({
        jobId: job.jobId,
        targetStage,
        status: 'IN_PROGRESS',
        notes: `Moved to ${this.formatStageName(targetStage)}`,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busyJobId.set(null)),
      )
      .subscribe({
        next: (res) => {
          this.statusMsg.set(res.message);
          this.loadBoard();
        },
        error: (err) => this.errorMsg.set(this.extractError(err, 'Could not advance stage.')),
      });
  }

  openDeliveryModal(job: KanbanJob): void {
    this.clearMessages();
    this.deliveryForm = {
      customerAddress: '',
      customerPhone: '',
      scheduledDate: new Date().toISOString().split('T')[0],
      driverName: '',
      lorryNumber: '',
      balanceDue: job.balanceDue ?? 0,
    };
    this.selectedJobForDelivery.set(job);
  }

  qcFail(job: KanbanJob, reworkStage: 'CUSHIONING_UPHOLSTERY' | 'SANDING_SPRAY_POLISHING'): void {
    this.clearMessages();
    this.busyJobId.set(job.jobId);

    this.finishingService
      .advanceStage({
        jobId: job.jobId,
        targetStage: reworkStage,
        status: 'FAILED',
        qcPassed: false,
        notes: `QC Failed — returned to ${this.formatStageName(reworkStage)} for rework.`,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busyJobId.set(null)),
      )
      .subscribe({
        next: (res) => {
          this.statusMsg.set(res.message);
          this.loadBoard();
        },
        error: (err) => this.errorMsg.set(this.extractError(err, 'QC rework update failed.')),
      });
  }

  submitDeliverySchedule(): void {
    const job = this.selectedJobForDelivery();
    if (!job) return;
    this.clearMessages();
    this.busyJobId.set(job.jobId);

    this.finishingService
      .scheduleDelivery({
        jobId: job.jobId,
        ...this.deliveryForm,
      })
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busyJobId.set(null)),
      )
      .subscribe({
        next: () => {
          this.statusMsg.set(`Delivery scheduled for ${job.jobTicketNo}.`);
          this.selectedJobForDelivery.set(null);
          this.loadBoard();
        },
        error: (err) => this.errorMsg.set(this.extractError(err, 'Could not schedule delivery.')),
      });
  }

  markDelivered(job: KanbanJob): void {
    this.clearMessages();
    this.busyJobId.set(job.jobId);

    this.finishingService
      .completeDelivery(job.jobId, true)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.busyJobId.set(null)),
      )
      .subscribe({
        next: (res) => {
          this.statusMsg.set(res.message);
          this.loadBoard();
        },
        error: (err) => this.errorMsg.set(this.extractError(err, 'Could not complete delivery.')),
      });
  }

  openHistoryModal(job: KanbanJob): void {
    this.selectedHistoryJob.set(job);
    this.historyEntries.set([]);
    this.historyLoading.set(true);

    this.finishingService
      .getJobHistory(job.jobId)
      .pipe(
        takeUntilDestroyed(this.destroyRef),
        finalize(() => this.historyLoading.set(false)),
      )
      .subscribe({
        next: (rows) => this.historyEntries.set(rows),
        error: (err) => this.errorMsg.set(this.extractError(err, 'Could not load stage history.')),
      });
  }

  formatStageName(stage: string): string {
    return stage
      .split('_')
      .map((part) => part.charAt(0) + part.slice(1).toLowerCase())
      .join(' ');
  }

  private clearMessages(): void {
    this.errorMsg.set('');
    this.statusMsg.set('');
  }

  private extractError(err: { status?: number; error?: { error?: string; message?: string } }, fallback: string): string {
    if (err?.status === 403) {
      return 'You do not have permission (production.edit) to modify finishing jobs.';
    }
    return err?.error?.error ?? err?.error?.message ?? fallback;
  }
}
