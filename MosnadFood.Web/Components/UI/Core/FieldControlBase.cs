using System.Linq.Expressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace MosnadFood.Web.Components.UI.Core;

/// <summary>
/// Shared accessible form-field base integrating optional <see cref="EditContext"/> validation,
/// explicit label/hint/error ARIA associations, and deterministic field IDs.
/// </summary>
public abstract class FieldControlBase<TValue> : ComponentBase, IDisposable
{
    private readonly string _generatedId = $"mf-{Guid.NewGuid():N}"[..11];
    private EditContext? _subscribedEditContext;
    private FieldIdentifier _fieldIdentifier;
    private bool _hasFieldIdentifier;

    [CascadingParameter]
    protected EditContext? CascadedEditContext { get; set; }

    [Parameter]
    public string? Id { get; set; }

    [Parameter]
    public string? Label { get; set; }

    [Parameter]
    public string? Hint { get; set; }

    [Parameter]
    public string? ErrorMessage { get; set; }

    [Parameter]
    public bool IsInvalid { get; set; }

    [Parameter]
    public bool Disabled { get; set; }

    [Parameter]
    public bool Required { get; set; }

    [Parameter]
    public bool ShowRequiredIndicator { get; set; } = true;

    [Parameter]
    public string? Class { get; set; }

    [Parameter]
    public TValue? Value { get; set; }

    [Parameter]
    public EventCallback<TValue?> ValueChanged { get; set; }

    [Parameter]
    public Expression<Func<TValue?>>? ValueExpression { get; set; }

    [Parameter(CaptureUnmatchedValues = true)]
    public IReadOnlyDictionary<string, object>? AdditionalAttributes { get; set; }

    protected virtual IReadOnlyDictionary<string, object>? ForwardedAttributes =>
        ComponentCss.WithoutClassAndReserved(
            AdditionalAttributes,
            "id", "type", "value", "checked", "disabled", "readonly", "required");

    protected string FieldId => string.IsNullOrWhiteSpace(Id) ? _generatedId : Id!;
    protected string HintId => $"{FieldId}-hint";
    protected string ErrorId => $"{FieldId}-error";

    protected string? EffectiveErrorMessage
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(ErrorMessage))
            {
                return ErrorMessage;
            }

            if (CascadedEditContext is not null && _hasFieldIdentifier)
            {
                return CascadedEditContext.GetValidationMessages(_fieldIdentifier).FirstOrDefault();
            }

            return null;
        }
    }

    protected bool EffectiveInvalid =>
        IsInvalid || !string.IsNullOrWhiteSpace(EffectiveErrorMessage);

    protected string? AriaDescribedBy
    {
        get
        {
            var hasHint = !string.IsNullOrWhiteSpace(Hint);
            var hasError = !string.IsNullOrWhiteSpace(EffectiveErrorMessage);

            return (hasHint, hasError) switch
            {
                (true, true) => $"{HintId} {ErrorId}",
                (true, false) => HintId,
                (false, true) => ErrorId,
                _ => null
            };
        }
    }

    protected override void OnParametersSet()
    {
        if (CascadedEditContext != _subscribedEditContext)
        {
            UnsubscribeValidation();
            _subscribedEditContext = CascadedEditContext;
            if (_subscribedEditContext is not null)
            {
                _subscribedEditContext.OnValidationStateChanged += HandleValidationStateChanged;
            }
        }

        if (ValueExpression is not null)
        {
            _fieldIdentifier = FieldIdentifier.Create(ValueExpression);
            _hasFieldIdentifier = true;
        }
        else
        {
            _hasFieldIdentifier = false;
        }
    }

    protected async Task SetCurrentValueAsync(TValue? value)
    {
        if (EqualityComparer<TValue>.Default.Equals(Value, value))
        {
            return;
        }

        Value = value;
        await ValueChanged.InvokeAsync(value);

        if (CascadedEditContext is not null && _hasFieldIdentifier)
        {
            CascadedEditContext.NotifyFieldChanged(_fieldIdentifier);
        }
    }

    private void HandleValidationStateChanged(object? sender, ValidationStateChangedEventArgs e) =>
        _ = InvokeAsync(StateHasChanged);

    private void UnsubscribeValidation()
    {
        if (_subscribedEditContext is not null)
        {
            _subscribedEditContext.OnValidationStateChanged -= HandleValidationStateChanged;
            _subscribedEditContext = null;
        }
    }

    public void Dispose()
    {
        UnsubscribeValidation();
        GC.SuppressFinalize(this);
    }
}
