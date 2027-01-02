import { Component, OnInit, inject } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { FinishingService, KanbanJob } from '../../services/finishing.service';

@Component({
  selector: 'app-finishing-board',
  standalone: true,
  imports: [CommonModule, FormsModule],
  templateUrl: './finishing-board.component.html',
})
export class FinishingBoardComponent implements OnInit {
  private finishingService = inject(FinishingService);

  jobs: KanbanJob[] = [];
  errorMsg = '';
  statusMsg = '';

  columns = [
    { stage: 2, title: 'Ready for Finishing', subtitle: 'Passed Framing' },
    { stage: 3, title: 'Stage 3: Cushioning', subtitle: 'Springs & Foam' },
    { stage: 4, title: 'Stage 4: Spray Polish', subtitle: 'Sanding & Lacquer' },
    { stage: 5, title: 'Stage 5: Quality Audit', subtitle: 'Pass / Fail Check' },
    { stage: 6, title: 'Stage 6: Delivered', subtitle: 'Doorstep Handover' },
  ];

  selectedJobForDelivery: KanbanJob | null = null;
  deliveryForm = {
    customerAddress: '',
    customerPhone: '',
    scheduledDate: new Date().toISOString().split('T')[0],
    driverName: '',
    lorryNumber: '',
    balanceDue: 0,
  };

  ngOnInit(): void {
    this.loadBoard();
  }

  loadBoard(): void {
    this.finishingService.getKanban().subscribe({
      next: (data) => (this.jobs = data),
      error: () => (this.errorMsg = 'Failed to load workshop finishing board.'),
    });
  }

  jobsInStage(stage: number): KanbanJob[] {
    return this.jobs.filter((j) => j.currentStage === stage);
  }

  moveNext(job: KanbanJob): void {
    this.clearMessages();
    const nextStage = job.currentStage + 1;
    this.finishingService
      .advanceStage({
        jobId: job.jobId,
        targetStage: nextStage,
        status: 'IN_PROGRESS',
        notes: `Moved to Stage ${nextStage}`,
      })
      .subscribe({
        next: (res) => {
          this.statusMsg = res.message;
          this.loadBoard();
        },
        error: (err) => (this.errorMsg = err.error?.error ?? 'Action failed.'),
      });
  }

  qcPass(job: KanbanJob): void {
    this.selectedJobForDelivery = job;
  }

  qcFail(job: KanbanJob, reworkStage: 3 | 4): void {
    this.clearMessages();
    this.finishingService
      .advanceStage({
        jobId: job.jobId,
        targetStage: reworkStage,
        status: 'FAILED',
        qcPassed: false,
        notes: `QC Failed — returned to Stage ${reworkStage} for rework.`,
      })
      .subscribe({
        next: (res) => {
          this.statusMsg = res.message;
          this.loadBoard();
        },
        error: (err) => (this.errorMsg = err.error?.error ?? 'QC update failed.'),
      });
  }

  submitDeliverySchedule(): void {
    if (!this.selectedJobForDelivery) return;
    this.clearMessages();

    this.finishingService
      .scheduleDelivery({
        jobId: this.selectedJobForDelivery.jobId,
        ...this.deliveryForm,
      })
      .subscribe({
        next: () => {
          this.statusMsg = `Delivery scheduled for Job #${this.selectedJobForDelivery!.jobId}.`;
          this.selectedJobForDelivery = null;
          this.loadBoard();
        },
        error: (err) => (this.errorMsg = err.error?.error ?? 'Could not schedule delivery.'),
      });
  }

  markDelivered(job: KanbanJob): void {
    this.clearMessages();
    this.finishingService.completeDelivery(job.jobId, true).subscribe({
      next: (res) => {
        this.statusMsg = res.message;
        this.loadBoard();
      },
      error: (err) => (this.errorMsg = err.error?.error ?? 'Could not complete delivery.'),
    });
  }

  private clearMessages(): void {
    this.errorMsg = '';
    this.statusMsg = '';
  }
}
