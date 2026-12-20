export interface ProductionJob {
  jobId: number;
  jobTicketNo: string;
  orderId?: number;
  furnitureType: string;
  timberType: string;
  currentStage: 'DESIGN_APPROVAL' | 'TIMBER_CUTTING_FRAMEWORK' | 'CUSHIONING_UPHOLSTERY' | 'SANDING_SPRAY_POLISHING' | 'QUALITY_INSPECTION' | 'DELIVERY';
  customerName: string;
  priority: 'NORMAL' | 'HIGH' | 'URGENT';
  dimensionsSpec: string;
  designNotes?: string;
  imageUrl?: string;
  createdAt: string;
  designApproved: boolean;
  designApprovedDate?: string;
  frameworkCompletedDate?: string;
  leadCarpenterId?: number;
  leadCarpenterName?: string;
  estimatedBoardFeet: number;
  cuttingChecklistCompleted: boolean;
  jointingChecklistCompleted: boolean;
  assemblyChecklistCompleted: boolean;
}

export interface CreateJobTicketRequest {
  furnitureType: string;
  timberType: string;
  customerName: string;
  priority: string;
  dimensionsSpec: string;
  designNotes?: string;
  imageUrl?: string;
  estimatedBoardFeet: number;
  timberRequirementsNotes?: string;
}

export interface ApproveDesignRequest {
  designNotes?: string;
  dimensionsSpec?: string;
}

export interface AssignCarpenterRequest {
  carpenterId: number;
}

export interface FrameworkChecklistRequest {
  cuttingCompleted: boolean;
  jointingCompleted: boolean;
  assemblyCompleted: boolean;
  notes?: string;
}

export interface CompleteFrameworkRequest {
  handoverNotes?: string;
}

export interface JobStageHistory {
  auditId: number;
  action: string;
  entityName: string;
  entityId?: number;
  oldValues?: string;
  newValues?: string;
  timestamp: string;
}

export interface CraftsmanOption {
  employeeId: number;
  fullName: string;
  employmentType: string;
}
