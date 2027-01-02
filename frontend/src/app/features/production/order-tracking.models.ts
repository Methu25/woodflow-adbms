export type TrackingStage =
  | 'AWAITING_RAW_FURNITURE'
  | 'CARPENTRY'
  | 'SPRAY_FINISHING'
  | 'READY_FOR_DELIVERY'
  | 'DELIVERED'
  | 'CANCELLED';

export type TrackingLocation = 'SUPPLIER' | 'WORKSHOP' | 'SHOWROOM' | 'DELIVERED';

export interface TrackingStageCount {
  stage: TrackingStage;
  label: string;
  description: string;
  count: number;
}

export interface TrackingDashboard {
  customStages: TrackingStageCount[];
  activeCustomTotal: number;
  handedOverAndHistoryTotal: number;
}

export interface TrackedOrder {
  trackingId: number;
  orderCode: string;
  orderType: 'CUSTOM';
  customOrderId?: number;
  productionJobId?: number;
  customerName: string;
  deliveryAddress: string;
  itemSummary: string;
  quantity: number;
  orderDate: string;
  currentStage: TrackingStage;
  currentLocation: TrackingLocation;
  linkedProductionStage?: string;
  agreedPrice: number;
  advancePaid: number;
  totalPaid: number;
  remainingBalance: number;
  paymentStatus: 'PAID' | 'PARTIAL' | 'UNPAID';
  isMember3Editable: boolean;
  canCancel: boolean;
  cancelledAt?: string;
  cancellationReason?: string;
  refundAmount?: number;
  deductionAmount?: number;
}

export interface TrackingHistoryEntry {
  historyId: number;
  eventType: string;
  fromStage?: string;
  toStage: string;
  location: string;
  note?: string;
  changedByUserId?: number;
  changedByName?: string;
  changedAt: string;
}

export interface CancellationPreview {
  isEligible: boolean;
  daysElapsed: number;
  withinSevenDays: boolean;
  advanceAmount: number;
  deductionAmount: number;
  refundAmount: number;
  policySummary: string;
}

export interface TrackedOrderDetail {
  order: TrackedOrder;
  allowedNextStages: TrackingStage[];
  cancellationPreview: CancellationPreview;
  history: TrackingHistoryEntry[];
}

export interface UpdateTrackingStageRequest {
  nextStage: TrackingStage;
  note?: string;
}

export interface EditTrackedOrderRequest {
  customerName: string;
  deliveryAddress: string;
  agreedPrice?: number;
}

export interface CancelTrackedOrderRequest {
  reason?: string;
}

export const STAGE_LABELS: Record<string, string> = {
  AWAITING_RAW_FURNITURE: 'Awaiting Raw Furniture',
  CARPENTRY: 'Carpentry',
  SPRAY_FINISHING: 'Handed Over → Finishing (Member 4)',
  READY_FOR_DELIVERY: 'Ready for Delivery (Member 4)',
  DELIVERED: 'Delivered',
  CANCELLED: 'Cancelled',
};

export const NEXT_STAGE_LABELS: Record<string, string> = {
  CARPENTRY: 'Move to Carpentry (Stage 2)',
  SPRAY_FINISHING: 'Hand Over to Finishing (Member 4)',
};

export const LOCATION_LABELS: Record<string, string> = {
  SUPPLIER: 'Supplier (Moratuwa)',
  WORKSHOP: 'Workshop (Kottawa)',
  SHOWROOM: 'Showroom (Kottawa)',
  DELIVERED: 'Delivered to Customer',
};

export const PRODUCTION_STAGE_LABELS: Record<string, string> = {
  DESIGN_APPROVAL: 'Stage 1: Design Approval',
  TIMBER_CUTTING_FRAMEWORK: 'Stage 2: Timber Cutting & Framework',
  CUSHIONING_UPHOLSTERY: 'Stage 3: Handed Over to Finishing (Member 4)',
  SANDING_SPRAY_POLISHING: 'Stage 4: Spray Finishing (Member 4)',
  QUALITY_INSPECTION: 'Stage 5: Quality Inspection (Member 4)',
  DELIVERY: 'Stage 6: Delivery (Member 4)',
};
