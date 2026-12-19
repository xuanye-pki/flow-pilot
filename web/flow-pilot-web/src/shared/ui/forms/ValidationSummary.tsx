import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';

export interface FormIssue {
  path: string;
  sectionId: string;
  message: string;
  severity: 'error' | 'warning' | 'info';
}

export function ValidationSummary({ issues, onLocate, canLocate }: {
  issues: readonly FormIssue[];
  onLocate?: (issue: FormIssue) => void;
  canLocate?: (issue: FormIssue) => boolean;
}) {
  if (!issues.length) return null;
  const severity = issues.some((issue) => issue.severity === 'error') ? 'error'
    : issues.some((issue) => issue.severity === 'warning') ? 'warning' : 'info';
  return <Alert severity={severity} sx={{ '& .MuiAlert-message': { minWidth: 0, overflowWrap: 'anywhere' } }}>
    <Box component="ul" sx={{ m: 0, pl: 2 }}>
      {issues.map((issue) => (
        <li key={JSON.stringify([issue.sectionId, issue.path, issue.severity, issue.message])}>
          {onLocate && (!canLocate || canLocate(issue)) ? <Button type="button" color="inherit" onClick={() => onLocate(issue)}
            sx={{ textAlign: 'start', overflowWrap: 'anywhere' }}>{issue.message}</Button> : issue.message}
        </li>
      ))}
    </Box>
  </Alert>;
}
