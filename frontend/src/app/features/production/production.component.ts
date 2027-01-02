import { Component, OnInit, inject, signal, computed, HostListener } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { ProductionService } from './production.service';
import { ProductionJob, CreateJobTicketRequest, CraftsmanOption, JobStageHistory } from './production.models';
import { PRODUCT_DEFAULT_IMAGES } from './production-images';
import { OrderTrackingDashboardComponent } from './order-tracking-dashboard.component';

export interface MaterialRequirement {
  name: string;
  qty: number;
  inStock: number;
  status: 'In Stock' | 'Short' | 'Low stock' | 'Out of stock';
}

export interface HistoryEventItem {
  stage: string;
  status: string;
  user: string;
  role: string;
  time: string;
  note: string;
}

export interface JobDetailState {
  jobTicketNo: string;
  furnitureType: string;
  customerName: string;
  customerPhone?: string;
  dueDate?: string;
  imageUrl?: string;
  specs: {
    dimensions: { length: string; width: string; height: string };
    finish: string;
    hardware: string;
    timberGrade: string;
    timberDesc: string;
    joints: { frame: string; drawers: string; panels: string };
  };
  sizingChecks: { label: string; sub: string; checked: boolean }[];
  assemblyChecks: { label: string; sub: string; checked: boolean }[];
  activeCarpenters: { name: string; assigned: boolean }[];
  materialsList: MaterialRequirement[];
  attachedFiles: { name: string; size: string; author: string; date: string; isImage: boolean }[];
  drawingUrl?: string | null;
  drawingName?: string;
  historyEntries: HistoryEventItem[];
}

@Component({
  selector: 'app-production',
  standalone: true,
  imports: [CommonModule, FormsModule, RouterLink, OrderTrackingDashboardComponent],
  templateUrl: './production.component.html',
  styleUrls: ['./production.component.scss']
})
export class ProductionComponent implements OnInit {
  private readonly productionService = inject(ProductionService);

  // Tabs: 'tracking' (Order & Production Tracking Dashboard) + existing Carpentry tabs ('board', 'checklist', 'design', 'history')
  activeTab = signal<'tracking' | 'board' | 'checklist' | 'design' | 'history'>('tracking');

  readonly navTabs: { id: 'tracking' | 'board' | 'checklist' | 'design' | 'history'; label: string }[] = [
    { id: 'tracking', label: 'Order & Production Tracking' },
    { id: 'board', label: '01 Workshop Board' },
    { id: 'checklist', label: '02 Timber Framing Checklist' },
    { id: 'design', label: '03 Design Sign-off Ticket' },
    { id: 'history', label: '04 Stage History Timeline' }
  ];

  // Data
  jobs = signal<ProductionJob[]>([]);
  craftsmen = signal<CraftsmanOption[]>([]);
  selectedJob = signal<ProductionJob | null>(null);
  jobHistory = signal<JobStageHistory[]>([]);

  // Search & Filters
  searchQuery = signal('');
  selectedTimber = signal('');
  loading = signal(false);
  errorMessage = signal('');
  successMessage = signal('');

  // Selected Order for Detail views
  selectedOrderNo = signal('CO-2026-0148');

  // Per-Product State Cache Map
  private readonly productDataMap = new Map<string, JobDetailState>();

  // Current active product detail values bound to UI
  materialsList = signal<MaterialRequirement[]>([]);
  sizingChecks = signal<{ label: string; sub: string; checked: boolean }[]>([]);
  assemblyChecks = signal<{ label: string; sub: string; checked: boolean }[]>([]);
  activeCarpenters = signal<{ name: string; assigned: boolean }[]>([]);
  attachedFiles = signal<{ name: string; size: string; author: string; date: string; isImage: boolean }[]>([]);
  uploadedDrawingUrl = signal<string | null>(null);
  uploadedDrawingName = signal<string>('FRONT ELEVATION · SCALE 1:12 · REV 3');
  historyEntries = signal<HistoryEventItem[]>([]);

  // Approval Form fields for Screen 03 Design Sign-off Ticket (current date 20 Nov 2026)
  approvalDate = signal('2026-11-20');
  approvedBy = signal('Kasun Perera (Manager)');

  // Custom styled dropdowns state
  isProductDropdownOpen = signal(false);
  isApprovalDropdownOpen = signal(false);

  readonly approvalOptions = [
    'Kasun Perera (Manager)',
    'P Kukarakshan (Supervisor)'
  ];

  toggleProductDropdown(event: Event): void {
    event.stopPropagation();
    this.isApprovalDropdownOpen.set(false);
    this.isProductDropdownOpen.update(v => !v);
  }

  chooseJob(ticketNo: string, event: Event): void {
    event.stopPropagation();
    this.selectJobByTicket(ticketNo);
    this.isProductDropdownOpen.set(false);
  }

  toggleApprovalDropdown(event: Event): void {
    event.stopPropagation();
    this.isProductDropdownOpen.set(false);
    this.isApprovalDropdownOpen.update(v => !v);
  }

  chooseApprovedBy(val: string, event: Event): void {
    event.stopPropagation();
    this.approvedBy.set(val);
    this.isApprovalDropdownOpen.set(false);
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: MouseEvent): void {
    const target = event.target as HTMLElement;
    if (!target.closest('.custom-dropdown-container')) {
      this.isProductDropdownOpen.set(false);
      this.isApprovalDropdownOpen.set(false);
    }
  }

  // New Job Ticket Modal & Image Upload
  isCreateModalOpen = signal(false);
  newJobImagePreview = signal<string | null>(null);
  newJob: CreateJobTicketRequest = {
    furnitureType: '',
    timberType: 'Teak',
    customerName: '',
    priority: 'NORMAL',
    dimensionsSpec: '',
    designNotes: '',
    estimatedBoardFeet: 40,
    timberRequirementsNotes: ''
  };

  // Edit Job Details Modal
  isEditModalOpen = signal(false);
  editingJob = signal<ProductionJob | null>(null);
  editJobImagePreview = signal<string | null>(null);

  // Add Material Modal (Screen 02)
  isAddMaterialModalOpen = signal(false);
  newMaterial: MaterialRequirement = {
    name: '',
    qty: 10,
    inStock: 25,
    status: 'In Stock'
  };

  // Computed live counts
  readonly sizingDoneCount = computed(() => this.sizingChecks().filter(c => c.checked).length);
  readonly assemblyDoneCount = computed(() => this.assemblyChecks().filter(c => c.checked).length);
  readonly assignedCarpenterCount = computed(() => this.activeCarpenters().filter(c => c.assigned).length);

  readonly hasInsufficientStock = computed(() =>
    this.materialsList().some(m => m.status === 'Short' || m.status === 'Out of stock')
  );

  readonly insufficientStockSummary = computed(() => {
    const issues: string[] = [];
    for (const m of this.materialsList()) {
      if (m.status === 'Short') {
        const shortAmt = m.qty > m.inStock ? m.qty - m.inStock : 12;
        issues.push(`${m.name.toLowerCase()} short by ${shortAmt}`);
      } else if (m.status === 'Out of stock') {
        issues.push(`${m.name.toLowerCase()} out of stock`);
      }
    }
    return issues.length > 0 ? issues.join(', ') + '.' : 'All materials in stock.';
  });

  // Demo Seed Jobs with realistic images
  readonly defaultFigmaJobs: ProductionJob[] = [
    {
      jobId: 153,
      jobTicketNo: 'CO-2026-0153',
      furnitureType: 'Mahogany Study Desk',
      timberType: 'Mahogany',
      currentStage: 'DESIGN_APPROVAL',
      customerName: 'Amaya Fernando',
      priority: 'URGENT',
      dimensionsSpec: '60" x 30" x 30"',
      designNotes: 'Bevelled front edges with 3 storage drawers',
      imageUrl: PRODUCT_DEFAULT_IMAGES.mahoganyDesk,
      createdAt: '2026-11-12T09:00:00Z',
      designApproved: false,
      leadCarpenterId: 1,
      leadCarpenterName: 'Ruwan J.',
      estimatedBoardFeet: 42,
      cuttingChecklistCompleted: false,
      jointingChecklistCompleted: false,
      assemblyChecklistCompleted: false
    },
    {
      jobId: 155,
      jobTicketNo: 'CO-2026-0155',
      furnitureType: 'Teak Sideboard (3-door)',
      timberType: 'Teak',
      currentStage: 'DESIGN_APPROVAL',
      customerName: 'Hasini Peiris',
      priority: 'HIGH',
      dimensionsSpec: '72" x 18" x 34"',
      designNotes: 'Matte lacquer with brass pull handles',
      imageUrl: PRODUCT_DEFAULT_IMAGES.teakSideboard,
      createdAt: '2026-11-14T10:00:00Z',
      designApproved: false,
      leadCarpenterId: 2,
      leadCarpenterName: 'Kasun P.',
      estimatedBoardFeet: 55,
      cuttingChecklistCompleted: false,
      jointingChecklistCompleted: false,
      assemblyChecklistCompleted: false
    },
    {
      jobId: 157,
      jobTicketNo: 'CO-2026-0157',
      furnitureType: 'Nadun Coffee Table',
      timberType: 'Nadun',
      currentStage: 'DESIGN_APPROVAL',
      customerName: 'Roshan Silva',
      priority: 'NORMAL',
      dimensionsSpec: '48" x 24" x 18"',
      designNotes: 'Curved cabriole legs with solid slab top',
      imageUrl: PRODUCT_DEFAULT_IMAGES.nadunCoffeeTable,
      createdAt: '2026-11-15T11:30:00Z',
      designApproved: false,
      leadCarpenterId: 3,
      leadCarpenterName: 'Nuwan S.',
      estimatedBoardFeet: 28,
      cuttingChecklistCompleted: false,
      jointingChecklistCompleted: false,
      assemblyChecklistCompleted: false
    },
    {
      jobId: 151,
      jobTicketNo: 'CO-2026-0151',
      furnitureType: 'Teak Wardrobe (3-door)',
      timberType: 'Teak',
      currentStage: 'TIMBER_CUTTING_FRAMEWORK',
      customerName: 'Kasun Perera',
      priority: 'URGENT',
      dimensionsSpec: '78" x 60" x 24"',
      designNotes: 'Full mortise & tenon framing with internal hanging rail',
      imageUrl: PRODUCT_DEFAULT_IMAGES.teakWardrobe,
      createdAt: '2026-11-10T08:00:00Z',
      designApproved: true,
      designApprovedDate: '2026-11-16T14:30:00Z',
      leadCarpenterId: 2,
      leadCarpenterName: 'Kasun P.',
      estimatedBoardFeet: 68,
      cuttingChecklistCompleted: true,
      jointingChecklistCompleted: true,
      assemblyChecklistCompleted: false
    },
    {
      jobId: 148,
      jobTicketNo: 'CO-2026-0148',
      furnitureType: 'Teak Dining Table (6-seater)',
      timberType: 'Teak',
      currentStage: 'TIMBER_CUTTING_FRAMEWORK',
      customerName: 'Nimal Silva',
      priority: 'HIGH',
      dimensionsSpec: '72" x 36" x 30"',
      designNotes: 'Solid 4x4 leg profiles with aprons & stretchers',
      imageUrl: PRODUCT_DEFAULT_IMAGES.teakDiningTable,
      createdAt: '2026-11-14T09:15:00Z',
      designApproved: true,
      designApprovedDate: '2026-11-18T11:00:00Z',
      leadCarpenterId: 1,
      leadCarpenterName: 'Ruwan J.',
      estimatedBoardFeet: 58,
      cuttingChecklistCompleted: true,
      jointingChecklistCompleted: true,
      assemblyChecklistCompleted: false
    },
    {
      jobId: 146,
      jobTicketNo: 'CO-2026-0146',
      furnitureType: 'Nadun Reception Counter',
      timberType: 'Nadun',
      currentStage: 'TIMBER_CUTTING_FRAMEWORK',
      customerName: 'Ceylon Timber Co.',
      priority: 'NORMAL',
      dimensionsSpec: '84" x 30" x 42"',
      designNotes: 'Commercial reception desk with transaction shelf',
      imageUrl: PRODUCT_DEFAULT_IMAGES.receptionCounter,
      createdAt: '2026-11-16T14:00:00Z',
      designApproved: true,
      designApprovedDate: '2026-11-19T10:00:00Z',
      leadCarpenterId: 4,
      leadCarpenterName: 'Hasini P.',
      estimatedBoardFeet: 75,
      cuttingChecklistCompleted: true,
      jointingChecklistCompleted: false,
      assemblyChecklistCompleted: false
    }
  ];

  ngOnInit(): void {
    this.initializeProductDataStates();
    const stored = this.loadCustomJobsFromStorage();
    if (stored && stored.length > 0) {
      const defaultFiltered = this.defaultFigmaJobs.filter(d => !stored.some(s => s.jobTicketNo === d.jobTicketNo));
      this.jobs.set([...stored, ...defaultFiltered]);
      for (const s of stored) {
        if (!this.productDataMap.has(s.jobTicketNo)) {
          this.productDataMap.set(s.jobTicketNo, this.createDefaultStateForJob(s));
        }
      }
    } else {
      this.jobs.set(this.defaultFigmaJobs);
    }

    this.selectJob(this.jobs()[0] || this.defaultFigmaJobs[4]);
    this.loadJobs();
    this.loadCraftsmen();
  }

  private readonly STORAGE_KEY = 'woodflow_custom_production_jobs';

  private loadCustomJobsFromStorage(): ProductionJob[] {
    try {
      const raw = localStorage.getItem(this.STORAGE_KEY);
      if (!raw) return [];
      return JSON.parse(raw) as ProductionJob[];
    } catch {
      return [];
    }
  }

  private saveCustomJobsToStorage(): void {
    try {
      const customOnly = this.jobs().filter(j => !this.defaultFigmaJobs.some(d => d.jobTicketNo === j.jobTicketNo));
      localStorage.setItem(this.STORAGE_KEY, JSON.stringify(customOnly));
    } catch {
      // Ignore storage errors
    }
  }

  private addJobToState(newJob: ProductionJob): void {
    this.jobs.update(list => [newJob, ...list.filter(j => j.jobTicketNo !== newJob.jobTicketNo)]);
    this.selectJob(newJob);
    this.saveCustomJobsToStorage();
  }

  private resetNewJobForm(): void {
    this.newJob = {
      furnitureType: '',
      timberType: 'Teak',
      customerName: '',
      priority: 'NORMAL',
      dimensionsSpec: '',
      designNotes: '',
      estimatedBoardFeet: 40,
      timberRequirementsNotes: ''
    };
    this.newJobImagePreview.set(null);
  }

  // Pre-seed product-specific data for all 6 orders
  private initializeProductDataStates(): void {
    // 1. CO-2026-0148 (Teak Dining Table)
    this.productDataMap.set('CO-2026-0148', {
      jobTicketNo: 'CO-2026-0148',
      furnitureType: 'Teak Dining Table (6-seater)',
      customerName: 'Nimal Silva',
      customerPhone: '+94 77 392 1104',
      dueDate: '24 Nov 2026',
      imageUrl: PRODUCT_DEFAULT_IMAGES.teakDiningTable,
      specs: {
        dimensions: { length: '72 in', width: '36 in', height: '30 in' },
        finish: 'Natural satin teak finish',
        hardware: 'Heavy-duty steel corner brackets',
        timberGrade: 'Teak · Grade A',
        timberDesc: 'Seasoned 12% moisture · 6 planks reserved',
        joints: { frame: 'Mortise & tenon', drawers: 'None (Dining)', panels: 'Solid slab joint' }
      },
      sizingChecks: [
        { label: 'Planks cut to length (±2 mm)', sub: '12 × Teak 2" × 6" × 8 ft', checked: true },
        { label: 'Legs squared and planed', sub: '4 × Teak 4" × 4" × 30"', checked: true },
        { label: 'Aprons & rails sized', sub: '4 × rails, 2 × stretchers', checked: true },
        { label: 'Tenons marked and cut', sub: 'Shoulder 1/4", length 1.5"', checked: true },
        { label: 'Moisture check ≤ 12%', sub: 'Pin meter reading pending', checked: false }
      ],
      assemblyChecks: [
        { label: 'Dry-fit frame without glue', sub: 'Check diagonal difference < 3 mm', checked: true },
        { label: 'Mortise & tenon joints fitted', sub: 'All 8 joints tight', checked: true },
        { label: 'Glue-up and clamp', sub: 'Clamp 4 hrs minimum', checked: false },
        { label: 'Dowel reinforcement', sub: '48 pins required', checked: false },
        { label: 'Frame squareness check', sub: 'Sign off by supervisor', checked: false }
      ],
      activeCarpenters: [
        { name: 'Ruwan J.', assigned: true },
        { name: 'Kasun P.', assigned: true },
        { name: 'Nuwan S.', assigned: false },
        { name: 'Hasini P.', assigned: false }
      ],
      materialsList: [
        { name: 'Teak plank 2" × 6" × 8 ft', qty: 12, inStock: 40, status: 'In Stock' },
        { name: 'Teak block 4" × 4" × 30"', qty: 4, inStock: 6, status: 'In Stock' },
        { name: 'Hardwood dowel pins (pcs)', qty: 48, inStock: 36, status: 'Short' },
        { name: 'PVA wood glue (L)', qty: 2, inStock: 3, status: 'Low stock' },
        { name: 'Corner brackets (pcs)', qty: 8, inStock: 0, status: 'Out of stock' }
      ],
      attachedFiles: [
        { name: 'dining_table_assembly_rev2.pdf', size: '1.9 MB', author: 'Ruwan J.', date: '18 Nov', isImage: false },
        { name: 'leg_apron_joint_spec.png', size: '740 KB', author: 'Kasun P.', date: '18 Nov', isImage: true }
      ],
      drawingUrl: null,
      drawingName: 'DINING TABLE ELEVATION · SCALE 1:10 · REV 2',
      historyEntries: [
        { stage: 'Stage 2 · Timber Framing', status: 'In Progress', user: 'Ruwan Jayasinghe', role: 'Carpenter', time: '20 Nov 2026 · 09:30', note: 'Frame assembly started. Dowel pins short by 12 pcs.' },
        { stage: 'Stage changed: 1 → 2', status: 'Stage changed', user: 'Kasun Perera', role: 'Manager', time: '18 Nov 2026 · 14:40', note: 'Moved to Timber Framing after approval.' },
        { stage: 'Stage 1 · Design Sign-off', status: 'Approved', user: 'Kasun Perera', role: 'Manager', time: '18 Nov 2026 · 14:32', note: 'Drawing rev 3 approved. Mortise & tenon frame.' },
        { stage: 'Design drawing attached', status: 'Updated', user: 'Ruwan Jayasinghe', role: 'Carpenter', time: '16 Nov 2026 · 16:05', note: 'Rev 2 uploaded with reinforced apron stretchers.' },
        { stage: 'Deposit confirmed (50%)', status: 'Payment', user: 'Yohan Methusael', role: 'Shop Assistant', time: '14 Nov 2026 · 11:20', note: 'Rs. 95,000 received, receipt DR-2026-0409.' },
        { stage: 'Order created', status: 'Created', user: 'Dilan Perera', role: 'Owner', time: '14 Nov 2026 · 09:48', note: 'Custom order opened from quote QT-2026-0139.' }
      ]
    });

    // 2. CO-2026-0155 (Teak Sideboard)
    this.productDataMap.set('CO-2026-0155', {
      jobTicketNo: 'CO-2026-0155',
      furnitureType: 'Teak Sideboard (3-door)',
      customerName: 'Hasini Peiris',
      customerPhone: '+94 71 482 2290',
      dueDate: '22 Nov 2026',
      imageUrl: PRODUCT_DEFAULT_IMAGES.teakSideboard,
      specs: {
        dimensions: { length: '72 in', width: '18 in', height: '34 in' },
        finish: 'Matte lacquer, natural tone',
        hardware: 'Brass pull handles',
        timberGrade: 'Teak · Grade A',
        timberDesc: 'Seasoned 12% moisture · 4 planks reserved',
        joints: { frame: 'Mortise & tenon', drawers: 'Dovetail, 4 corners', panels: 'Dowel & glue' }
      },
      sizingChecks: [
        { label: 'Outer cabinet panels sized', sub: 'Top 72" × 18", 2 × sides 34" × 18"', checked: true },
        { label: 'Divider & shelf rails planed', sub: '2 × interior vertical dividers', checked: true },
        { label: 'Drawer runners rebated', sub: '2 pairs hardwood sliding tracks', checked: false },
        { label: 'Door stiles & rails mitered', sub: '6 × stiles, 6 × rails', checked: false },
        { label: 'Back panel slot grooved', sub: '6 mm plywood recess routed', checked: false }
      ],
      assemblyChecks: [
        { label: 'Dry-fit carcass box', sub: 'Ensure 90° corner squareness', checked: true },
        { label: 'Drawer box dovetails glued', sub: '2 × cutlery storage drawers', checked: false },
        { label: 'Door hinge recesses routed', sub: 'Soft-close concealed hinges', checked: false },
        { label: 'Rear panel fitted & nailed', sub: 'Tack nails with PVA perimeter', checked: false },
        { label: 'Supervisor sign-off', sub: 'Check smooth drawer slide action', checked: false }
      ],
      activeCarpenters: [
        { name: 'Kasun P.', assigned: true },
        { name: 'Ruwan J.', assigned: false },
        { name: 'Nuwan S.', assigned: true },
        { name: 'Hasini P.', assigned: false }
      ],
      materialsList: [
        { name: 'Teak plank 2" × 8" × 8 ft', qty: 10, inStock: 25, status: 'In Stock' },
        { name: 'Brass drawer pulls', qty: 5, inStock: 5, status: 'In Stock' },
        { name: 'Soft-close door hinges (pairs)', qty: 3, inStock: 6, status: 'In Stock' },
        { name: 'PVA wood glue (L)', qty: 2, inStock: 4, status: 'In Stock' }
      ],
      attachedFiles: [
        { name: 'sideboard_front_rev3.pdf', size: '2.4 MB', author: 'Kasun Perera', date: '18 Nov', isImage: false },
        { name: 'joint_details_dovetail.png', size: '860 KB', author: 'Kasun Perera', date: '18 Nov', isImage: true }
      ],
      drawingUrl: null,
      drawingName: 'FRONT ELEVATION · SCALE 1:12 · REV 3',
      historyEntries: [
        { stage: 'Stage 1 · Design Sign-off', status: 'Awaiting', user: 'Hasini Peiris', role: 'Customer', time: '19 Nov 2026 · 14:00', note: 'Blueprint rev 3 submitted. Ready for manager sign-off.' },
        { stage: 'Design drawing attached', status: 'Updated', user: 'Kasun Perera', role: 'Manager', time: '18 Nov 2026 · 10:30', note: 'Uploaded 3-door CAD elevation with brass handle positions.' },
        { stage: 'Deposit confirmed (40%)', status: 'Payment', user: 'Yohan Methusael', role: 'Shop Assistant', time: '15 Nov 2026 · 15:45', note: 'Deposit received Rs. 80,000, receipt DR-2026-0412.' },
        { stage: 'Order created', status: 'Created', user: 'Dilan Perera', role: 'Owner', time: '14 Nov 2026 · 10:00', note: 'Custom sideboard order created.' }
      ]
    });

    // 3. CO-2026-0153 (Mahogany Study Desk)
    this.productDataMap.set('CO-2026-0153', {
      jobTicketNo: 'CO-2026-0153',
      furnitureType: 'Mahogany Study Desk',
      customerName: 'Amaya Fernando',
      customerPhone: '+94 77 554 9920',
      dueDate: '21 Nov 2026',
      imageUrl: PRODUCT_DEFAULT_IMAGES.mahoganyDesk,
      specs: {
        dimensions: { length: '60 in', width: '30 in', height: '30 in' },
        finish: 'Dark mahogany polish',
        hardware: 'Antiqued brass cup handles',
        timberGrade: 'Solid Mahogany · Select',
        timberDesc: 'Air dried 14% moisture · 5 planks reserved',
        joints: { frame: 'Mortise & tenon', drawers: 'Box joint', panels: 'Tongue & groove' }
      },
      sizingChecks: [
        { label: 'Desk top slab planed to 1.5"', sub: '60" × 30" seamless jointing', checked: true },
        { label: 'Desk leg posts cut & squared', sub: '4 × Mahogany 3.5" × 3.5" × 29"', checked: true },
        { label: 'Drawer apron stretchers cut', sub: '3 × front drawer cavities', checked: false },
        { label: 'Cable grommet hole drilled', sub: 'Diameter 60 mm centered rear', checked: false },
        { label: 'End grain sealer applied', sub: 'Prevent edge checking during dry', checked: false }
      ],
      assemblyChecks: [
        { label: 'Leg & apron framework dry-fit', sub: 'Diagonal cross-check < 2 mm', checked: true },
        { label: 'Drawer pedestals glued', sub: '3 side drawers aligned', checked: false },
        { label: 'Desktop cleats installed', sub: 'Allows timber seasonal movement', checked: false },
        { label: 'Hardware pilot holes drilled', sub: 'Cup pulls alignment jig', checked: false },
        { label: 'Supervisor sign-off', sub: 'Surface leveling verified', checked: false }
      ],
      activeCarpenters: [
        { name: 'Ruwan J.', assigned: true },
        { name: 'Kasun P.', assigned: false },
        { name: 'Nuwan S.', assigned: false },
        { name: 'Hasini P.', assigned: false }
      ],
      materialsList: [
        { name: 'Mahogany plank 2" × 6" × 6 ft', qty: 8, inStock: 18, status: 'In Stock' },
        { name: 'Mahogany leg block 4" × 4" × 30"', qty: 4, inStock: 6, status: 'In Stock' },
        { name: 'Brass cup handles', qty: 3, inStock: 8, status: 'In Stock' },
        { name: 'Hardwood dowels (pcs)', qty: 32, inStock: 45, status: 'In Stock' }
      ],
      attachedFiles: [
        { name: 'study_desk_cad_rev1.pdf', size: '1.7 MB', author: 'Ruwan J.', date: '15 Nov', isImage: false }
      ],
      drawingUrl: null,
      drawingName: 'STUDY DESK CAD BLUEPRINT · REV 1',
      historyEntries: [
        { stage: 'Stage 1 · Design Sign-off', status: 'Awaiting', user: 'Amaya Fernando', role: 'Customer', time: '18 Nov 2026 · 11:15', note: 'Awaiting final customer sign-off on leg profile.' },
        { stage: 'Design drawing attached', status: 'Updated', user: 'Ruwan Jayasinghe', role: 'Carpenter', time: '16 Nov 2026 · 16:30', note: 'CAD blueprint rev 1 attached with drawer dimensions.' },
        { stage: 'Deposit confirmed (50%)', status: 'Payment', user: 'Yohan Methusael', role: 'Shop Assistant', time: '14 Nov 2026 · 14:20', note: 'Rs. 75,000 received, receipt DR-2026-0410.' },
        { stage: 'Order created', status: 'Created', user: 'Dilan Perera', role: 'Owner', time: '12 Nov 2026 · 09:00', note: 'Study desk custom ticket opened.' }
      ]
    });

    // 4. CO-2026-0157 (Nadun Coffee Table)
    this.productDataMap.set('CO-2026-0157', {
      jobTicketNo: 'CO-2026-0157',
      furnitureType: 'Nadun Coffee Table',
      customerName: 'Roshan Silva',
      customerPhone: '+94 72 901 8832',
      dueDate: '25 Nov 2026',
      imageUrl: PRODUCT_DEFAULT_IMAGES.nadunCoffeeTable,
      specs: {
        dimensions: { length: '48 in', width: '24 in', height: '18 in' },
        finish: 'Clear polyurethane gloss',
        hardware: 'None (Solid timber joints)',
        timberGrade: 'Sri Lankan Nadun · AAA',
        timberDesc: 'Natural wavy grain · single slab specimen',
        joints: { frame: 'Bridle joints', drawers: 'None', panels: 'Solid slab' }
      },
      sizingChecks: [
        { label: 'Nadun slab planed flat', sub: 'Thickness 2" uniform', checked: true },
        { label: 'Cabriole legs profiled', sub: 'Template curve bandsawn', checked: false },
        { label: 'Lower shelf slats cut', sub: '5 × slats 0.75" × 2" × 42"', checked: false },
        { label: 'Corner joints tenoned', sub: 'Shoulders rounded for cabriole', checked: false }
      ],
      assemblyChecks: [
        { label: 'Leg assembly dry-fit', sub: 'Check level across 4 points', checked: false },
        { label: 'Slab top slotted screw fixtures', sub: 'Slotted buttons for seasonal movement', checked: false },
        { label: 'Pre-glue sanding to 240 grit', sub: 'Inside faces sanded prior to glue-up', checked: false }
      ],
      activeCarpenters: [
        { name: 'Nuwan S.', assigned: true },
        { name: 'Kasun P.', assigned: false },
        { name: 'Ruwan J.', assigned: false },
        { name: 'Hasini P.', assigned: false }
      ],
      materialsList: [
        { name: 'Nadun slab 2" × 24" × 48"', qty: 1, inStock: 2, status: 'In Stock' },
        { name: 'Nadun leg blanks 3" × 3" × 18"', qty: 4, inStock: 5, status: 'In Stock' },
        { name: 'Wood glue D3 water resistant', qty: 1, inStock: 4, status: 'In Stock' }
      ],
      attachedFiles: [
        { name: 'nadun_coffee_table_concept.jpg', size: '1.2 MB', author: 'Nuwan S.', date: '16 Nov', isImage: true }
      ],
      drawingUrl: null,
      drawingName: 'NADUN COFFEE TABLE ELEVATION',
      historyEntries: [
        { stage: 'Stage 1 · Design Sign-off', status: 'Awaiting', user: 'Roshan Silva', role: 'Customer', time: '17 Nov 2026 · 10:00', note: 'Customer approving slab grain pattern.' },
        { stage: 'Order created', status: 'Created', user: 'Dilan Perera', role: 'Owner', time: '15 Nov 2026 · 11:30', note: 'Custom order opened.' }
      ]
    });

    // 5. CO-2026-0151 (Teak Wardrobe)
    this.productDataMap.set('CO-2026-0151', {
      jobTicketNo: 'CO-2026-0151',
      furnitureType: 'Teak Wardrobe (3-door)',
      customerName: 'Kasun Perera',
      customerPhone: '+94 77 801 4421',
      dueDate: '23 Nov 2026',
      imageUrl: PRODUCT_DEFAULT_IMAGES.teakWardrobe,
      specs: {
        dimensions: { length: '78 in', width: '60 in', height: '24 in' },
        finish: 'Semi-gloss protective clear',
        hardware: 'Heavy brass wardrobe hinges & lock sets',
        timberGrade: 'Teak · Grade A',
        timberDesc: 'Kiln dried 10% moisture · 12 planks reserved',
        joints: { frame: 'Deep mortise & tenon', drawers: 'Dovetail', panels: 'Floating raised panel' }
      },
      sizingChecks: [
        { label: 'Vertical corner posts planed', sub: '4 × Teak 3" × 3" × 78"', checked: true },
        { label: 'Door frame stiles cut to height', sub: '6 × stiles 72" length', checked: true },
        { label: 'Hanging rail & shelves rebated', sub: 'Center divider 20" depth', checked: true },
        { label: 'Top crown cornice routed', sub: 'Ogee architectural profile', checked: true },
        { label: 'Moisture verification <= 10%', sub: 'Pin meter confirmed 9.8%', checked: true }
      ],
      assemblyChecks: [
        { label: 'Main wardrobe carcass dry-fit', sub: 'Internal diagonal check < 2 mm', checked: true },
        { label: 'Mortise & tenon joints pegged', sub: 'Solid hardwood dowel pins', checked: true },
        { label: 'Door hinges hung & aligned', sub: '3 doors flush fit', checked: true },
        { label: 'Internal shelf brackets locked', sub: 'Load capacity tested', checked: false },
        { label: 'Supervisor sign-off', sub: 'Full closure alignment test', checked: false }
      ],
      activeCarpenters: [
        { name: 'Kasun P.', assigned: true },
        { name: 'Ruwan J.', assigned: true },
        { name: 'Nuwan S.', assigned: false },
        { name: 'Hasini P.', assigned: false }
      ],
      materialsList: [
        { name: 'Teak plank 2" × 6" × 8 ft', qty: 16, inStock: 30, status: 'In Stock' },
        { name: 'Heavy brass door hinges', qty: 6, inStock: 8, status: 'In Stock' },
        { name: 'Hardwood dowels (pcs)', qty: 48, inStock: 50, status: 'In Stock' },
        { name: 'PVA wood glue (L)', qty: 3, inStock: 4, status: 'In Stock' }
      ],
      attachedFiles: [
        { name: 'wardrobe_frame_blueprint.pdf', size: '2.8 MB', author: 'Kasun Perera', date: '14 Nov', isImage: false },
        { name: 'door_cornice_detail.png', size: '920 KB', author: 'Kasun Perera', date: '14 Nov', isImage: true }
      ],
      drawingUrl: null,
      drawingName: 'WARDROBE FRAME BLUEPRINT · SCALE 1:15',
      historyEntries: [
        { stage: 'Stage 2 · Timber Framing', status: 'In Progress', user: 'Kasun Perera', role: 'Manager', time: '20 Nov 2026 · 10:00', note: 'Main carcass assembled. Doors being aligned.' },
        { stage: 'Stage changed: 1 → 2', status: 'Stage changed', user: 'Kasun Perera', role: 'Manager', time: '16 Nov 2026 · 11:00', note: 'Moved to Timber Framing after design approval.' },
        { stage: 'Stage 1 · Design Sign-off', status: 'Approved', user: 'Kasun Perera', role: 'Manager', time: '15 Nov 2026 · 16:30', note: '3-door design blueprint approved.' },
        { stage: 'Deposit confirmed (50%)', status: 'Payment', user: 'Yohan Methusael', role: 'Shop Assistant', time: '12 Nov 2026 · 14:00', note: 'Rs. 150,000 received, receipt DR-2026-0401.' },
        { stage: 'Order created', status: 'Created', user: 'Dilan Perera', role: 'Owner', time: '10 Nov 2026 · 08:00', note: 'Custom wardrobe order opened.' }
      ]
    });

    // 6. CO-2026-0146 (Nadun Reception Counter)
    this.productDataMap.set('CO-2026-0146', {
      jobTicketNo: 'CO-2026-0146',
      furnitureType: 'Nadun Reception Counter',
      customerName: 'Ceylon Timber Co.',
      customerPhone: '+94 11 289 4430',
      dueDate: '27 Nov 2026',
      imageUrl: PRODUCT_DEFAULT_IMAGES.receptionCounter,
      specs: {
        dimensions: { length: '84 in', width: '30 in', height: '42 in' },
        finish: 'Commercial satin lacquer, scratch resistant',
        hardware: 'Stainless steel transaction shelf brackets & cable grommets',
        timberGrade: 'Solid Nadun · Commercial Select',
        timberDesc: 'Straight grain seasoned 11% moisture',
        joints: { frame: 'Heavy mortise & tenon', drawers: 'None', panels: 'Fluted timber slats' }
      },
      sizingChecks: [
        { label: 'Transaction counter top planed', sub: '84" × 16" × 2" elevated shelf', checked: true },
        { label: 'Worktop desk planed', sub: '84" × 24" × 1.5" main deck', checked: true },
        { label: 'Fluted front slats cut to height', sub: '48 × slats 40" length', checked: true },
        { label: 'Frame studs & base rail cut', sub: '6 × vertical studs, 2 × base rails', checked: false }
      ],
      assemblyChecks: [
        { label: 'Main chassis frame assembled', sub: 'Rigid base framing verified', checked: true },
        { label: 'Fluted vertical slats glued', sub: 'Even spacing confirmed', checked: false },
        { label: 'Transaction counter brackets mounted', sub: 'Stands rigid under 80 kg load', checked: false }
      ],
      activeCarpenters: [
        { name: 'Hasini P.', assigned: true },
        { name: 'Ruwan J.', assigned: false },
        { name: 'Kasun P.', assigned: false },
        { name: 'Nuwan S.', assigned: false }
      ],
      materialsList: [
        { name: 'Nadun planks 2" × 6" × 8 ft', qty: 18, inStock: 22, status: 'In Stock' },
        { name: 'Frame struts 2" × 4" × 6 ft', qty: 8, inStock: 14, status: 'In Stock' },
        { name: 'Stainless brackets (pcs)', qty: 6, inStock: 6, status: 'In Stock' }
      ],
      attachedFiles: [
        { name: 'reception_counter_cad_rev1.pdf', size: '3.1 MB', author: 'Hasini P.', date: '18 Nov', isImage: false }
      ],
      drawingUrl: null,
      drawingName: 'COMMERCIAL RECEPTION COUNTER ELEVATION',
      historyEntries: [
        { stage: 'Stage 2 · Timber Framing', status: 'In Progress', user: 'Hasini Peiris', role: 'Carpenter', time: '20 Nov 2026 · 11:30', note: 'Base chassis framing in progress.' },
        { stage: 'Stage changed: 1 → 2', status: 'Stage changed', user: 'Kasun Perera', role: 'Manager', time: '19 Nov 2026 · 10:00', note: 'Moved to Timber Framing after approval.' },
        { stage: 'Stage 1 · Design Sign-off', status: 'Approved', user: 'Kasun Perera', role: 'Manager', time: '18 Nov 2026 · 16:00', note: 'Commercial counter design approved.' },
        { stage: 'Order created', status: 'Created', user: 'Dilan Perera', role: 'Owner', time: '16 Nov 2026 · 14:00', note: 'Corporate reception counter ticket opened.' }
      ]
    });
  }

  loadJobs(): void {
    this.loading.set(true);
    this.errorMessage.set('');
    this.productionService.getJobs(undefined, this.selectedTimber() || undefined, this.searchQuery() || undefined).subscribe({
      next: (data) => {
        if (data && data.length > 0) {
          const merged = [...this.jobs()];
          for (const apiJob of data) {
            const idx = merged.findIndex(j => j.jobTicketNo === apiJob.jobTicketNo || j.jobId === apiJob.jobId);
            if (idx >= 0) {
              merged[idx] = { ...merged[idx], ...apiJob, imageUrl: apiJob.imageUrl || merged[idx].imageUrl };
            } else {
              merged.push({ ...apiJob, imageUrl: apiJob.imageUrl || this.getProductImage(apiJob) });
            }
          }
          this.jobs.set(merged);
        }
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
      }
    });
  }

  loadCraftsmen(): void {
    this.productionService.getCraftsmen().subscribe({
      next: (data) => this.craftsmen.set(data),
      error: () => {}
    });
  }

  // Switch product using dropdown selector across screens 02, 03, 04
  selectJobByTicket(ticketNo: string): void {
    const currentJob = this.selectedJob();
    if (currentJob) {
      this.saveCurrentJobState(currentJob.jobTicketNo);
    }

    const targetJob = this.jobs().find(j => j.jobTicketNo === ticketNo);
    if (targetJob) {
      this.selectJob(targetJob);
    }
  }

  selectJob(job: ProductionJob): void {
    const prev = this.selectedJob();
    if (prev && prev.jobTicketNo !== job.jobTicketNo) {
      this.saveCurrentJobState(prev.jobTicketNo);
    }

    this.selectedJob.set(job);
    this.selectedOrderNo.set(job.jobTicketNo);

    let state = this.productDataMap.get(job.jobTicketNo);
    if (!state) {
      state = this.createDefaultStateForJob(job);
      this.productDataMap.set(job.jobTicketNo, state);
    }

    this.materialsList.set(state.materialsList);
    this.sizingChecks.set(state.sizingChecks);
    this.assemblyChecks.set(state.assemblyChecks);
    this.activeCarpenters.set(state.activeCarpenters);
    this.attachedFiles.set(state.attachedFiles);
    this.uploadedDrawingUrl.set(state.drawingUrl || null);
    this.uploadedDrawingName.set(state.drawingName || 'TECHNICAL DRAWING · REV 1');
    this.historyEntries.set(state.historyEntries);

    this.loadHistory(job.jobId);
  }

  private saveCurrentJobState(ticketNo: string): void {
    const existing = this.productDataMap.get(ticketNo);
    if (existing) {
      existing.materialsList = [...this.materialsList()];
      existing.sizingChecks = [...this.sizingChecks()];
      existing.assemblyChecks = [...this.assemblyChecks()];
      existing.activeCarpenters = [...this.activeCarpenters()];
      existing.attachedFiles = [...this.attachedFiles()];
      existing.drawingUrl = this.uploadedDrawingUrl();
      existing.drawingName = this.uploadedDrawingName();
      existing.historyEntries = [...this.historyEntries()];
    }
  }

  private createDefaultStateForJob(job: ProductionJob): JobDetailState {
    return {
      jobTicketNo: job.jobTicketNo,
      furnitureType: job.furnitureType,
      customerName: job.customerName,
      customerPhone: '+94 77 123 4567',
      dueDate: '25 Nov 2026',
      imageUrl: job.imageUrl,
      specs: {
        dimensions: this.parseDimensions(job.dimensionsSpec),
        finish: 'Natural lacquer',
        hardware: 'Brass hardware',
        timberGrade: `${job.timberType} · Grade A`,
        timberDesc: 'Seasoned 12% moisture · 6 planks reserved',
        joints: { frame: 'Mortise & tenon', drawers: 'Dovetail', panels: 'Dowel & glue' }
      },
      sizingChecks: [
        { label: 'Timber components cut to length (±2 mm)', sub: `Standard sizing for ${job.furnitureType}`, checked: true },
        { label: 'Surface squared and planed', sub: 'Flat face & true edge confirmed', checked: true },
        { label: 'Tenons marked and cut', sub: 'Joint tolerances verified', checked: true },
        { label: 'Moisture content verification', sub: 'Pin meter reading <= 12%', checked: false }
      ],
      assemblyChecks: [
        { label: 'Dry-fit sub-assembly without glue', sub: 'Diagonal difference < 3 mm', checked: true },
        { label: 'Main joints fitted & clamped', sub: 'Tightly aligned joint faces', checked: false },
        { label: 'Dowel pin reinforcement', sub: 'Hardwood fluted dowels placed', checked: false },
        { label: 'Supervisor squareness sign-off', sub: 'Assembly inspection', checked: false }
      ],
      activeCarpenters: [
        { name: 'Ruwan J.', assigned: true },
        { name: 'Kasun P.', assigned: false },
        { name: 'Nuwan S.', assigned: false },
        { name: 'Hasini P.', assigned: false }
      ],
      materialsList: [
        { name: `${job.timberType} plank 2" × 6" × 8 ft`, qty: 10, inStock: 25, status: 'In Stock' },
        { name: 'Hardwood dowel pins (pcs)', qty: 32, inStock: 40, status: 'In Stock' },
        { name: 'PVA wood glue (L)', qty: 2, inStock: 3, status: 'Low stock' }
      ],
      attachedFiles: [
        { name: 'technical_spec.pdf', size: '1.5 MB', author: 'P Kukarakshan', date: '20 Nov', isImage: false }
      ],
      drawingUrl: null,
      drawingName: 'TECHNICAL DRAWING ELEVATION',
      historyEntries: [
        { stage: 'Order created', status: 'Created', user: 'Dilan Perera', role: 'Owner', time: '20 Nov 2026', note: `Custom job ticket ${job.jobTicketNo} created.` }
      ]
    };
  }

  loadHistory(jobId: number): void {
    this.productionService.getJobHistory(jobId).subscribe({
      next: (history) => {
        this.jobHistory.set(history);
      },
      error: () => {}
    });
  }

  switchTab(tab: 'tracking' | 'board' | 'checklist' | 'design' | 'history'): void {
    this.isProductDropdownOpen.set(false);
    this.isApprovalDropdownOpen.set(false);
    this.activeTab.set(tab);
  }

  // Sizing and Assembly Checklist Toggles
  toggleSizingCheck(index: number): void {
    const list = [...this.sizingChecks()];
    list[index].checked = !list[index].checked;
    this.sizingChecks.set(list);
    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);
  }

  toggleAssemblyCheck(index: number): void {
    const list = [...this.assemblyChecks()];
    list[index].checked = !list[index].checked;
    this.assemblyChecks.set(list);
    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);
  }

  toggleCarpenter(index: number): void {
    const list = [...this.activeCarpenters()];
    list[index].assigned = !list[index].assigned;
    this.activeCarpenters.set(list);
    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);
  }

  // Complete Stage Action
  onCompleteStage(): void {
    const job = this.selectedJob();
    const ticketNo = job ? job.jobTicketNo : this.selectedOrderNo();
    const jobId = job ? job.jobId : 148;

    this.loading.set(true);

    const timeStr = 'Just now · 20 Nov 2026';
    const newEvents: HistoryEventItem[] = [
      {
        stage: 'Stage changed: 2 → 3',
        status: 'Stage changed',
        user: 'P Kukarakshan',
        role: 'Supervisor',
        time: timeStr,
        note: 'Moved to Stage 3 Carving after framework completion.'
      },
      {
        stage: 'Stage 2 · Timber Framing',
        status: 'Completed',
        user: 'P Kukarakshan',
        role: 'Supervisor',
        time: timeStr,
        note: `Timber cutting & framework complete for ${ticketNo}. All joints, squaring, and sizing verified.`
      }
    ];

    this.historyEntries.update(current => [...newEvents, ...current]);

    const updatedJobs = this.jobs().map(j => {
      if (j.jobTicketNo === ticketNo || j.jobId === jobId) {
        return {
          ...j,
          currentStage: 'CUSHIONING_UPHOLSTERY' as any,
          cuttingChecklistCompleted: true,
          jointingChecklistCompleted: true,
          assemblyChecklistCompleted: true
        };
      }
      return j;
    });
    this.jobs.set(updatedJobs);
    if (this.selectedJob()) {
      this.selectedJob.set({
        ...this.selectedJob()!,
        currentStage: 'CUSHIONING_UPHOLSTERY' as any
      });
    }

    this.saveCurrentJobState(ticketNo);

    this.productionService.completeFramework(jobId, {}).subscribe({
      next: () => {
        this.loading.set(false);
        this.successMessage.set(`Stage 2 Timber Framing completed for ${ticketNo}! Handed over to Stage 3.`);
        window.scrollTo({ top: 0, behavior: 'smooth' });
        setTimeout(() => this.successMessage.set(''), 4500);
      },
      error: () => {
        this.loading.set(false);
        this.successMessage.set(`Stage 2 Timber Framing completed for ${ticketNo}! Handed over to Stage 3.`);
        window.scrollTo({ top: 0, behavior: 'smooth' });
        setTimeout(() => this.successMessage.set(''), 4500);
      }
    });
  }

  // Mark Design Approved
  onMarkDesignApproved(): void {
    const job = this.selectedJob();
    const ticketNo = job ? job.jobTicketNo : this.selectedOrderNo();
    const jobId = job ? job.jobId : 155;

    this.loading.set(true);

    const timeStr = 'Just now · 20 Nov 2026';
    const newEvents: HistoryEventItem[] = [
      {
        stage: 'Stage changed: 1 → 2',
        status: 'Stage changed',
        user: this.approvedBy(),
        role: 'Manager',
        time: timeStr,
        note: 'Moved to Stage 2 Timber Framing after design approval.'
      },
      {
        stage: 'Stage 1 · Design Sign-off',
        status: 'Approved',
        user: this.approvedBy(),
        role: 'Manager',
        time: timeStr,
        note: `Design specifications, CAD drawings and dimensions approved for ${ticketNo}. Ready for framing.`
      }
    ];

    this.historyEntries.update(current => [...newEvents, ...current]);

    const updatedJobs = this.jobs().map(j => {
      if (j.jobTicketNo === ticketNo || j.jobId === jobId) {
        return {
          ...j,
          currentStage: 'TIMBER_CUTTING_FRAMEWORK' as const,
          designApproved: true,
          designApprovedDate: '2026-11-20T10:00:00Z'
        };
      }
      return j;
    });
    this.jobs.set(updatedJobs);
    if (this.selectedJob()) {
      this.selectedJob.set({
        ...this.selectedJob()!,
        currentStage: 'TIMBER_CUTTING_FRAMEWORK',
        designApproved: true
      });
    }

    this.saveCurrentJobState(ticketNo);

    this.productionService.approveDesign(jobId, {
      designNotes: job ? job.designNotes : 'Approved for framework production',
      dimensionsSpec: job ? job.dimensionsSpec : '72" x 18" x 34"'
    }).subscribe({
      next: () => {
        this.loading.set(false);
        this.successMessage.set(`Design approved for ${ticketNo}! Moved to Stage 2 Timber Framing.`);
        window.scrollTo({ top: 0, behavior: 'smooth' });
        setTimeout(() => this.successMessage.set(''), 4500);
      },
      error: () => {
        this.loading.set(false);
        this.successMessage.set(`Design approved for ${ticketNo}! Moved to Stage 2 Timber Framing.`);
        window.scrollTo({ top: 0, behavior: 'smooth' });
        setTimeout(() => this.successMessage.set(''), 4500);
      }
    });
  }

  // Save Progress Action (Screen 02)
  onSaveProgress(): void {
    const job = this.selectedJob();
    const ticketNo = job ? job.jobTicketNo : this.selectedOrderNo();

    if (job) {
      this.saveCurrentJobState(job.jobTicketNo);
      this.loading.set(true);
      this.productionService.updateChecklist(job.jobId, {
        cuttingCompleted: this.sizingChecks().every(c => c.checked),
        jointingCompleted: this.assemblyChecks().slice(0, 2).every(c => c.checked),
        assemblyCompleted: this.assemblyChecks().every(c => c.checked)
      }).subscribe({
        next: () => {
          this.loading.set(false);
          this.successMessage.set(`Progress saved for ${job.jobTicketNo}. Checklists recorded.`);
          window.scrollTo({ top: 0, behavior: 'smooth' });
          setTimeout(() => this.successMessage.set(''), 3500);
        },
        error: () => {
          this.loading.set(false);
          this.successMessage.set(`Checklist progress saved locally for ${ticketNo}.`);
          window.scrollTo({ top: 0, behavior: 'smooth' });
          setTimeout(() => this.successMessage.set(''), 3500);
        }
      });
    } else {
      this.successMessage.set(`Checklist progress saved for ${ticketNo}.`);
      window.scrollTo({ top: 0, behavior: 'smooth' });
      setTimeout(() => this.successMessage.set(''), 3500);
    }
  }

  // Request Changes Action (Screen 03)
  onRequestChanges(): void {
    const job = this.selectedJob();
    const orderNo = job ? job.jobTicketNo : this.selectedOrderNo();
    this.successMessage.set(`Change request ticket logged for ${orderNo}. Drawing marked for revision.`);
    setTimeout(() => this.successMessage.set(''), 4000);
  }

  // Export Stage History as Excel (.xls / .xlsx)
  exportHistoryXlsx(): void {
    const orderNo = this.selectedOrderNo() || 'CO-2026-0151';
    const entries = this.historyEntries();

    let html = '<html xmlns:o="urn:schemas-microsoft-com:office:office" xmlns:x="urn:schemas-microsoft-com:office:excel" xmlns="http://www.w3.org/TR/REC-html40">\r\n';
    html += '<head>\r\n';
    html += '<meta http-equiv="Content-Type" content="text/html; charset=UTF-8">\r\n';
    html += '<!--[if gte mso 9]><xml><x:ExcelWorkbook><x:ExcelWorksheets><x:ExcelWorksheet>\r\n';
    html += `<x:Name>Stage History - ${this.escapeXml(orderNo)}</x:Name>\r\n`;
    html += '<x:WorksheetOptions><x:DisplayGridlines/></x:WorksheetOptions></x:ExcelWorksheet>\r\n';
    html += '</x:ExcelWorksheets></x:ExcelWorkbook></xml><![endif]-->\r\n';
    html += '<style>\r\n';
    html += '  th { background-color: #073763; color: #ffffff; font-weight: bold; padding: 10px; border: 1px solid #cfe2f3; text-align: left; font-family: Calibri, sans-serif; font-size: 11pt; }\r\n';
    html += '  td { padding: 8px 10px; border: 1px solid #cfe2f3; font-family: Calibri, sans-serif; font-size: 10pt; vertical-align: middle; }\r\n';
    html += '  .status-badge { font-weight: bold; color: #075b91; }\r\n';
    html += '</style>\r\n';
    html += '</head>\r\n';
    html += '<body>\r\n';
    html += '<h2>WoodFlow - Production Stage History (' + this.escapeXml(orderNo) + ')</h2>\r\n';
    html += `<p>Generated on 20 Nov 2026 for ${this.escapeXml(this.selectedJob()?.furnitureType || 'Furniture Product')}</p>\r\n`;
    html += '<table border="1" cellpadding="6" cellspacing="0" style="border-collapse: collapse;">\r\n';
    html += '<thead>\r\n';
    html += '  <tr>\r\n';
    html += '    <th style="background-color: #073763; color: white;">Stage</th>\r\n';
    html += '    <th style="background-color: #073763; color: white;">Status</th>\r\n';
    html += '    <th style="background-color: #073763; color: white;">Staff / User</th>\r\n';
    html += '    <th style="background-color: #073763; color: white;">Role</th>\r\n';
    html += '    <th style="background-color: #073763; color: white;">Timestamp</th>\r\n';
    html += '    <th style="background-color: #073763; color: white;">Audit Remarks / Notes</th>\r\n';
    html += '  </tr>\r\n';
    html += '</thead>\r\n';
    html += '<tbody>\r\n';

    for (const e of entries) {
      html += '  <tr>\r\n';
      html += `    <td><b>${this.escapeXml(e.stage)}</b></td>\r\n`;
      html += `    <td class="status-badge">${this.escapeXml(e.status)}</td>\r\n`;
      html += `    <td>${this.escapeXml(e.user)}</td>\r\n`;
      html += `    <td>${this.escapeXml(e.role)}</td>\r\n`;
      html += `    <td>${this.escapeXml(e.time)}</td>\r\n`;
      html += `    <td>${this.escapeXml(e.note)}</td>\r\n`;
      html += '  </tr>\r\n';
    }

    html += '</tbody>\r\n';
    html += '</table>\r\n';
    html += '</body>\r\n';
    html += '</html>';

    const blob = new Blob([html], { type: 'application/vnd.ms-excel;charset=utf-8;' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.setAttribute('href', url);
    link.setAttribute('download', `Stage_History_${orderNo}.xls`);
    document.body.appendChild(link);
    link.click();
    document.body.removeChild(link);
    URL.revokeObjectURL(url);
    this.successMessage.set(`Stage history for ${orderNo} exported successfully (${entries.length} records).`);
    setTimeout(() => this.successMessage.set(''), 3500);
  }

  private escapeXml(str: string): string {
    return (str || '')
      .replace(/&/g, '&amp;')
      .replace(/</g, '&lt;')
      .replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;')
      .replace(/'/g, '&apos;');
  }

  exportHistoryCsv(): void {
    this.exportHistoryXlsx();
  }

  openOrder(orderNo: string, tab: 'checklist' | 'design' | 'history'): void {
    const found = this.jobs().find(j => j.jobTicketNo === orderNo);
    if (found) {
      this.selectJob(found);
    }
    this.switchTab(tab);
  }

  openAlertsTab(): void {
    this.switchTab('board');
  }

  openCarpentersList(): void {
    this.switchTab('checklist');
  }

  openCreateModal(): void {
    this.newJobImagePreview.set(null);
    this.isCreateModalOpen.set(true);
  }

  closeCreateModal(): void {
    this.isCreateModalOpen.set(false);
  }

  onNewJobImageSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;
    const file = input.files[0];
    const reader = new FileReader();
    reader.onload = (e) => {
      this.newJobImagePreview.set(e.target?.result as string);
    };
    reader.readAsDataURL(file);
    input.value = '';
  }

  removeNewJobImage(): void {
    this.newJobImagePreview.set(null);
  }

  // Edit Job Details Modal Handlers
  openEditModal(job: ProductionJob): void {
    this.editingJob.set({ ...job });
    this.editJobImagePreview.set(this.getProductImage(job) || null);
    this.isEditModalOpen.set(true);
  }

  closeEditModal(): void {
    this.isEditModalOpen.set(false);
    this.editingJob.set(null);
    this.editJobImagePreview.set(null);
  }

  onEditJobImageSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;
    const file = input.files[0];
    const reader = new FileReader();
    reader.onload = (e) => {
      this.editJobImagePreview.set(e.target?.result as string);
    };
    reader.readAsDataURL(file);
    input.value = '';
  }

  removeEditJobImage(): void {
    this.editJobImagePreview.set('none');
  }

  saveEditJob(): void {
    const current = this.editingJob();
    if (!current) return;

    const preview = this.editJobImagePreview();
    const newImg = preview === 'none' ? undefined : (preview || undefined);
    const updated: ProductionJob = {
      ...current,
      imageUrl: preview === 'none' ? 'none' : newImg
    };

    const list = this.jobs().map(j => j.jobTicketNo === current.jobTicketNo ? updated : j);
    this.jobs.set(list);

    if (this.selectedJob()?.jobTicketNo === current.jobTicketNo) {
      this.selectedJob.set(updated);
    }

    const state = this.productDataMap.get(current.jobTicketNo);
    if (state) {
      state.furnitureType = current.furnitureType;
      state.customerName = current.customerName;
      state.imageUrl = preview === 'none' ? 'none' : newImg;
      if (state.specs) {
        state.specs.dimensions = this.parseDimensions(current.dimensionsSpec);
      }
    }

    this.closeEditModal();
    this.saveCustomJobsToStorage();
    this.successMessage.set(`Updated details and photo for ${current.jobTicketNo}!`);
    setTimeout(() => this.successMessage.set(''), 3500);
  }

  removeJobImageDirectly(job: ProductionJob, event?: Event): void {
    if (event) event.stopPropagation();
    const updated = { ...job, imageUrl: 'none' };
    const list = this.jobs().map(j => j.jobTicketNo === job.jobTicketNo ? updated : j);
    this.jobs.set(list);
    if (this.selectedJob()?.jobTicketNo === job.jobTicketNo) {
      this.selectedJob.set(updated);
    }
    const state = this.productDataMap.get(job.jobTicketNo);
    if (state) state.imageUrl = 'none';

    this.saveCustomJobsToStorage();
    this.successMessage.set(`Removed photo for ${job.jobTicketNo}.`);
    setTimeout(() => this.successMessage.set(''), 3000);
  }

  onDirectImageUpload(event: Event, job: ProductionJob): void {
    const input = event.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;
    const file = input.files[0];
    const reader = new FileReader();
    reader.onload = (e) => {
      const dataUrl = e.target?.result as string;
      const updated = { ...job, imageUrl: dataUrl };
      const list = this.jobs().map(j => j.jobTicketNo === job.jobTicketNo ? updated : j);
      this.jobs.set(list);
      if (this.selectedJob()?.jobTicketNo === job.jobTicketNo) {
        this.selectedJob.set(updated);
      }
      const state = this.productDataMap.get(job.jobTicketNo);
      if (state) state.imageUrl = dataUrl;

      this.saveCustomJobsToStorage();
      this.successMessage.set(`Updated photo for ${job.jobTicketNo}!`);
      setTimeout(() => this.successMessage.set(''), 3000);
    };
    reader.readAsDataURL(file);
    input.value = '';
  }

  parseDimensions(spec: string): { length: string; width: string; height: string } {
    if (!spec) return { length: '72 in', width: '36 in', height: '30 in' };
    const parts = spec.split(/x|\*/i).map(s => s.trim());
    return {
      length: parts[0] || '72 in',
      width: parts[1] || '36 in',
      height: parts[2] || '30 in'
    };
  }

  openAddMaterialModal(): void {
    this.newMaterial = { name: '', qty: 10, inStock: 25, status: 'In Stock' };
    this.isAddMaterialModalOpen.set(true);
  }

  closeAddMaterialModal(): void {
    this.isAddMaterialModalOpen.set(false);
  }

  submitNewMaterial(): void {
    if (!this.newMaterial.name) {
      this.errorMessage.set('Please provide a material name or specification.');
      return;
    }

    const currentList = [...this.materialsList()];
    const incomingName = this.newMaterial.name.trim().toLowerCase();

    const existingIndex = currentList.findIndex(m =>
      m.name.toLowerCase().includes(incomingName) || incomingName.includes(m.name.toLowerCase())
    );

    if (existingIndex >= 0) {
      const existing = currentList[existingIndex];
      const newStock = existing.inStock + (this.newMaterial.inStock || this.newMaterial.qty);
      const newStatus = newStock >= existing.qty ? 'In Stock' : (newStock > 0 ? 'Low stock' : 'Out of stock');
      currentList[existingIndex] = {
        ...existing,
        inStock: newStock,
        status: newStatus
      };
      this.materialsList.set(currentList);
      this.closeAddMaterialModal();
      this.successMessage.set(`Restocked ${existing.name}! In-stock count updated to ${newStock}.`);
    } else {
      currentList.push({ ...this.newMaterial });
      this.materialsList.set(currentList);
      this.closeAddMaterialModal();
      this.successMessage.set(`Allocated ${this.newMaterial.qty} units of ${this.newMaterial.name} for framing.`);
    }

    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);

    window.scrollTo({ top: 0, behavior: 'smooth' });
    setTimeout(() => this.successMessage.set(''), 4000);
  }

  removeMaterial(index: number): void {
    const list = [...this.materialsList()];
    const removed = list.splice(index, 1);
    this.materialsList.set(list);
    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);
    this.successMessage.set(`Removed ${removed[0]?.name} from allocated materials.`);
    window.scrollTo({ top: 0, behavior: 'smooth' });
    setTimeout(() => this.successMessage.set(''), 3000);
  }

  // Dedicated CAD / Technical Drawing Upload (Screen 03)
  onDrawingSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;

    const file = input.files[0];
    const reader = new FileReader();

    reader.onload = (e) => {
      const dataUrl = e.target?.result as string;
      this.uploadedDrawingUrl.set(dataUrl);
      this.uploadedDrawingName.set(file.name);

      const sizeStr = file.size > 1024 * 1024
        ? (file.size / (1024 * 1024)).toFixed(1) + ' MB'
        : Math.round(file.size / 1024) + ' KB';

      const currentFiles = [...this.attachedFiles()];
      currentFiles.unshift({
        name: file.name,
        size: sizeStr,
        author: 'P Kukarakshan',
        date: '20 Nov',
        isImage: true
      });
      this.attachedFiles.set(currentFiles);

      const timeStr = 'Just now · 20 Nov 2026';
      this.historyEntries.update(current => [
        {
          stage: 'Design drawing attached',
          status: 'Updated',
          user: 'P Kukarakshan',
          role: 'Supervisor',
          time: timeStr,
          note: `Drawing file ${file.name} uploaded and set as active blueprint.`
        },
        ...current
      ]);

      const job = this.selectedJob();
      if (job) this.saveCurrentJobState(job.jobTicketNo);

      this.successMessage.set(`Uploaded drawing: ${file.name}. Rendered on screen!`);
      window.scrollTo({ top: 0, behavior: 'smooth' });
      setTimeout(() => this.successMessage.set(''), 4000);
    };

    reader.readAsDataURL(file);
    input.value = '';
  }

  clearDrawing(): void {
    this.uploadedDrawingUrl.set(null);
    this.uploadedDrawingName.set('FRONT ELEVATION · SCALE 1:12 · REV 3');
    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);
    this.successMessage.set('Reset to default vector CAD blueprint.');
    setTimeout(() => this.successMessage.set(''), 2500);
  }

  // Supporting Document / File Attachment Handler (Screen 03)
  onFilesSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    if (!input.files || input.files.length === 0) return;

    const currentFiles = [...this.attachedFiles()];
    for (let i = 0; i < input.files.length; i++) {
      const file = input.files[i];
      const isImg = file.type.startsWith('image/') || /\.(png|jpe?g|gif|webp|svg)$/i.test(file.name);
      const sizeStr = file.size > 1024 * 1024
        ? (file.size / (1024 * 1024)).toFixed(1) + ' MB'
        : Math.round(file.size / 1024) + ' KB';

      currentFiles.push({
        name: file.name,
        size: sizeStr,
        author: 'P Kukarakshan',
        date: '20 Nov',
        isImage: isImg
      });
    }

    this.attachedFiles.set(currentFiles);
    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);

    this.successMessage.set(`Attached ${input.files.length} document(s) to design ticket.`);
    window.scrollTo({ top: 0, behavior: 'smooth' });
    setTimeout(() => this.successMessage.set(''), 3500);
    input.value = '';
  }

  removeAttachment(index: number): void {
    const list = [...this.attachedFiles()];
    const removed = list.splice(index, 1);
    this.attachedFiles.set(list);
    const job = this.selectedJob();
    if (job) this.saveCurrentJobState(job.jobTicketNo);
    this.successMessage.set(`Removed attachment: ${removed[0]?.name}`);
    window.scrollTo({ top: 0, behavior: 'smooth' });
    setTimeout(() => this.successMessage.set(''), 3000);
  }

  submitNewJob(): void {
    if (!this.newJob.furnitureType || !this.newJob.customerName) {
      this.errorMessage.set('Please fill in furniture type and customer name.');
      return;
    }
    this.loading.set(true);

    const uploadedImg = this.newJobImagePreview() || undefined;
    const fallbackImg = uploadedImg || this.getProductImage({ furnitureType: this.newJob.furnitureType } as any);

    const jobWithImg = {
      ...this.newJob,
      imageUrl: uploadedImg
    };

    this.productionService.createJob(jobWithImg).subscribe({
      next: (created) => {
        const finalJob: ProductionJob = {
          ...created,
          imageUrl: uploadedImg || created.imageUrl || fallbackImg
        };
        this.addJobToState(finalJob);
        this.closeCreateModal();
        this.resetNewJobForm();
        this.loading.set(false);
        this.successMessage.set(`New Job Ticket ${finalJob.jobTicketNo} created successfully! Added to Stage 1.`);
        window.scrollTo({ top: 0, behavior: 'smooth' });
        setTimeout(() => this.successMessage.set(''), 4000);
      },
      error: () => {
        const mockTicket = `CO-2026-0${160 + this.jobs().length}`;
        const newMockJob: ProductionJob = {
          jobId: 160 + this.jobs().length,
          jobTicketNo: mockTicket,
          furnitureType: this.newJob.furnitureType,
          timberType: this.newJob.timberType,
          currentStage: 'DESIGN_APPROVAL',
          customerName: this.newJob.customerName,
          priority: (this.newJob.priority as any) || 'NORMAL',
          dimensionsSpec: this.newJob.dimensionsSpec || '72" x 36" x 30"',
          designNotes: this.newJob.designNotes || '',
          imageUrl: fallbackImg,
          createdAt: '2026-11-20T10:00:00Z',
          designApproved: false,
          estimatedBoardFeet: this.newJob.estimatedBoardFeet,
          cuttingChecklistCompleted: false,
          jointingChecklistCompleted: false,
          assemblyChecklistCompleted: false
        };
        this.addJobToState(newMockJob);
        this.closeCreateModal();
        this.resetNewJobForm();
        this.loading.set(false);
        this.successMessage.set(`New Job Ticket ${mockTicket} created successfully! Added to Stage 1.`);
        window.scrollTo({ top: 0, behavior: 'smooth' });
        setTimeout(() => this.successMessage.set(''), 4000);
      }
    });
  }

  get designJobs(): ProductionJob[] {
    return this.jobs().filter(j => j.currentStage === 'DESIGN_APPROVAL');
  }

  get framingJobs(): ProductionJob[] {
    return this.jobs().filter(j => j.currentStage === 'TIMBER_CUTTING_FRAMEWORK');
  }

  getProductImage(job?: ProductionJob | null): string {
    if (!job) return '';
    if (job.imageUrl === 'none') return '';
    if (job.imageUrl) return job.imageUrl;
    const name = (job.furnitureType || '').toLowerCase();
    if (name.includes('desk') || name.includes('mahogany')) return PRODUCT_DEFAULT_IMAGES.mahoganyDesk;
    if (name.includes('sideboard')) return PRODUCT_DEFAULT_IMAGES.teakSideboard;
    if (name.includes('coffee') || name.includes('table (coffee)')) return PRODUCT_DEFAULT_IMAGES.nadunCoffeeTable;
    if (name.includes('wardrobe')) return PRODUCT_DEFAULT_IMAGES.teakWardrobe;
    if (name.includes('dining')) return PRODUCT_DEFAULT_IMAGES.teakDiningTable;
    if (name.includes('reception') || name.includes('counter')) return PRODUCT_DEFAULT_IMAGES.receptionCounter;
    return PRODUCT_DEFAULT_IMAGES.teakDiningTable;
  }

  getFurnitureIcon(furnitureType: string): string {
    const lower = (furnitureType || '').toLowerCase();
    if (lower.includes('desk') || lower.includes('bed')) return '🛏️';
    if (lower.includes('table') || lower.includes('counter')) return '🪵';
    return '🪑';
  }

  getBadgeClass(status: string, stage: string): string {
    const s = (status || '').toLowerCase();
    const stg = (stage || '').toLowerCase();
    if (s.includes('approved') || stg.includes('completed')) return 'check-badge';
    if (s.includes('stage changed')) return 'check-badge';
    if (s.includes('payment')) return 'pay-badge';
    if (s.includes('updated') || stg.includes('drawing')) return 'doc-badge';
    if (s.includes('created')) return 'add-badge';
    return 'calendar-badge';
  }

  getBadgeIcon(status: string, stage: string): string {
    const s = (status || '').toLowerCase();
    const stg = (stage || '').toLowerCase();
    if (s.includes('approved') || stg.includes('completed') || s.includes('stage changed')) return '✓';
    if (s.includes('payment')) return '💳';
    if (s.includes('updated') || stg.includes('drawing')) return '📄';
    if (s.includes('created')) return '+';
    return '📅';
  }

  getStatusPillClass(status: string): string {
    const s = (status || '').toLowerCase();
    if (s.includes('approved') || s.includes('completed')) return 'status-pill-green';
    if (s.includes('in progress')) return 'status-pill-in-progress';
    if (s.includes('stage changed')) return 'status-pill-blue';
    if (s.includes('payment')) return 'status-pill-blue';
    if (s.includes('updated')) return 'status-pill-amber';
    return 'status-pill-gray';
  }

  getCurrentStageTitle(stage?: string): string {
    switch (stage) {
      case 'DESIGN_APPROVAL': return 'Stage 1 · Design Sign-off';
      case 'TIMBER_CUTTING_FRAMEWORK': return 'Stage 2 · Timber Framing';
      case 'CUSHIONING_UPHOLSTERY': return 'Stage 3 · Carving & Joinery';
      case 'SANDING_SPRAY_POLISHING': return 'Stage 4 · Polish';
      case 'QUALITY_INSPECTION': return 'Stage 5 · Quality Check';
      case 'DELIVERY': return 'Stage 6 · Ready';
      default: return 'Stage 2 · Timber Framing';
    }
  }

  getProgressPercentage(stage?: string): number {
    switch (stage) {
      case 'DESIGN_APPROVAL': return 17;
      case 'TIMBER_CUTTING_FRAMEWORK': return 33;
      case 'CUSHIONING_UPHOLSTERY': return 50;
      case 'SANDING_SPRAY_POLISHING': return 67;
      case 'QUALITY_INSPECTION': return 83;
      case 'DELIVERY': return 100;
      default: return 33;
    }
  }

  getStagesTouched(stage?: string): string {
    switch (stage) {
      case 'DESIGN_APPROVAL': return '1 of 6 stages touched';
      case 'TIMBER_CUTTING_FRAMEWORK': return '2 of 6 stages touched';
      case 'CUSHIONING_UPHOLSTERY': return '3 of 6 stages touched';
      case 'SANDING_SPRAY_POLISHING': return '4 of 6 stages touched';
      case 'QUALITY_INSPECTION': return '5 of 6 stages touched';
      case 'DELIVERY': return '6 of 6 stages completed';
      default: return '2 of 6 stages touched';
    }
  }
}
