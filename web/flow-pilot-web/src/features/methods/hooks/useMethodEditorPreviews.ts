import { useEffect } from 'react';
import type { MethodEditorController } from '../store/methodEditorController';
import type { MethodEditorState } from '../store/methodEditorTypes';

interface UseMethodEditorPreviewsOptions {
  controller: MethodEditorController;
  visible: boolean;
  section: string;
  canPreviewCalibration: boolean;
  methodId: MethodEditorState['methodId'];
  editSeq: MethodEditorState['editSeq'];
  loadState: MethodEditorState['loadState'];
  draftVersion: number | undefined;
}

/**
 * Coordinates debounced server-side scan and calibration previews for the active editor draft.
 * Cancels in-flight preview requests immediately when inputs change or the tab unmounts.
 */
export function useMethodEditorPreviews({
  controller,
  visible,
  section,
  canPreviewCalibration,
  methodId,
  editSeq,
  loadState,
  draftVersion,
}: UseMethodEditorPreviewsOptions) {
  useEffect(() => {
    if (!visible || section !== 'acquisition' || loadState !== 'ready') return;
    const request = new AbortController();
    const timer = window.setTimeout(() => void controller.requestScanPreview(request.signal), 160);
    return () => {
      window.clearTimeout(timer);
      request.abort();
    };
  }, [controller, section, editSeq, loadState, visible]);

  useEffect(() => {
    if (!canPreviewCalibration) return;
    const request = new AbortController();
    const timer = window.setTimeout(() => void controller.requestCalibrationPreview(request.signal), 160);
    return () => {
      window.clearTimeout(timer);
      request.abort();
    };
  }, [canPreviewCalibration, controller, methodId, editSeq, draftVersion]);
}
