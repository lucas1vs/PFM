using Microsoft.AspNetCore.Mvc;
using PFM.Application.CreditCards;
using PFM.Application.Transactions;

namespace PFM.API.Controllers;

/// <summary>
/// Cartões de crédito do usuário logado, com as compras, as faturas e os pagamentos. Exige login (política padrão) e
/// CSRF nos métodos que alteram dados. Não há DELETE: cartão é arquivado e compra é estornada.
/// Erros: 400 dados inválidos, 404 inexistente ou de outro usuário, 409 nome repetido ou operação simultânea no
/// cartão, 422 regra (ex.: acima do limite, cartão arquivado, pagamento maior que a fatura).
/// </summary>
[ApiController]
[Route("api/v1/credit-cards")]
[Produces("application/json")]
public sealed class CreditCardsController(
    CreditCardService cards, CardPurchaseService purchases, CardInvoiceService invoices) : ControllerBase
{
    // ---------- Cartões ----------

    /// <summary>Lista em ordem de nome, com limite utilizado e disponível. Arquivados só com <c>?includeArchived=true</c>.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<CreditCardResponse>>(StatusCodes.Status200OK)]
    public Task<IReadOnlyList<CreditCardResponse>> List([FromQuery] bool includeArchived, CancellationToken cancellationToken) =>
        cards.ListAsync(includeArchived, cancellationToken);

    [HttpGet("{id:guid}")]
    [ProducesResponseType<CreditCardResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<CreditCardResponse> Get(Guid id, CancellationToken cancellationToken) => cards.GetAsync(id, cancellationToken);

    [HttpPost]
    [ProducesResponseType<CreditCardResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(CreateCreditCardRequest request, CancellationToken cancellationToken)
    {
        var created = await cards.CreateAsync(request, cancellationToken);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    /// <summary>Nome, limite e dias. Dias novos valem a partir do próximo ciclo.</summary>
    [HttpPatch("{id:guid}")]
    [ProducesResponseType<CreditCardResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public Task<CreditCardResponse> Update(Guid id, UpdateCreditCardRequest request, CancellationToken cancellationToken) =>
        cards.UpdateAsync(id, request, cancellationToken);

    /// <summary>Arquivado não recebe compras; pagar faturas e estornar compras continuam permitidos.</summary>
    [HttpPost("{id:guid}/archive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken cancellationToken)
    {
        await cards.ArchiveAsync(id, cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/unarchive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Unarchive(Guid id, CancellationToken cancellationToken)
    {
        await cards.UnarchiveAsync(id, cancellationToken);
        return NoContent();
    }

    // ---------- Compras ----------

    /// <summary>Período obrigatório (<c>from</c> e <c>to</c>, até 366 dias), pela data da compra, da mais recente para a mais antiga.</summary>
    [HttpGet("{id:guid}/purchases")]
    [ProducesResponseType<PagedResponse<CardPurchaseResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<PagedResponse<CardPurchaseResponse>> ListPurchases(
        Guid id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken cancellationToken,
        [FromQuery] int page = 1, [FromQuery] int pageSize = TransactionQuery.DefaultPageSize) =>
        purchases.ListAsync(id, new CardPurchaseQuery(from, to, page, pageSize), cancellationToken);

    [HttpGet("{id:guid}/purchases/{purchaseId:guid}")]
    [ProducesResponseType<CardPurchaseDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<CardPurchaseDetailResponse> GetPurchase(Guid id, Guid purchaseId, CancellationToken cancellationToken) =>
        purchases.GetAsync(id, purchaseId, cancellationToken);

    /// <summary>Compra à vista ou em até 48 parcelas. É despesa na data dela e não mexe no saldo de nenhuma fonte.</summary>
    [HttpPost("{id:guid}/purchases")]
    [ProducesResponseType<CardPurchaseDetailResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> CreatePurchase(Guid id, CreateCardPurchaseRequest request, CancellationToken cancellationToken)
    {
        var created = await purchases.CreateAsync(id, request, cancellationToken);
        return CreatedAtAction(nameof(GetPurchase), new { id, purchaseId = created.Purchase.Id }, created);
    }

    /// <summary>Só descrição e categoria. Valor, data e parcelas são corrigidos com estorno.</summary>
    [HttpPatch("{id:guid}/purchases/{purchaseId:guid}")]
    [ProducesResponseType<CardPurchaseDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public Task<CardPurchaseDetailResponse> UpdatePurchase(
        Guid id, Guid purchaseId, UpdateCardPurchaseRequest request, CancellationToken cancellationToken) =>
        purchases.UpdateAsync(id, purchaseId, request, cancellationToken);

    /// <summary>Estorna no todo (sem <c>amount</c>: tudo o que falta) ou em parte. Vira crédito na fatura da data do estorno.</summary>
    [HttpPost("{id:guid}/purchases/{purchaseId:guid}/refunds")]
    [ProducesResponseType<CardRefundResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> RefundPurchase(
        Guid id, Guid purchaseId, RefundCardPurchaseRequest request, CancellationToken cancellationToken)
    {
        var refund = await purchases.RefundAsync(id, purchaseId, request, cancellationToken);
        return CreatedAtAction(nameof(GetPurchase), new { id, purchaseId }, refund);
    }

    // ---------- Faturas ----------

    /// <summary>Faturas da mais antiga para a mais nova, inclusive as futuras que já têm parcelas. A do ciclo atual aparece sempre, com <c>id</c> nulo se ainda não tem nenhum movimento.</summary>
    [HttpGet("{id:guid}/invoices")]
    [ProducesResponseType<IReadOnlyList<CardInvoiceResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<IReadOnlyList<CardInvoiceResponse>> ListInvoices(Guid id, CancellationToken cancellationToken) =>
        invoices.ListAsync(id, cancellationToken);

    /// <summary>Fatura com as parcelas, os estornos e os pagamentos.</summary>
    [HttpGet("{id:guid}/invoices/{invoiceId:guid}")]
    [ProducesResponseType<CardInvoiceDetailResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public Task<CardInvoiceDetailResponse> GetInvoice(Guid id, Guid invoiceId, CancellationToken cancellationToken) =>
        invoices.GetAsync(id, invoiceId, cancellationToken);

    /// <summary>
    /// Paga no todo ou em parte, com a fonte escolhida: cria um lançamento <c>CardPayment</c>, que reduz o saldo e não é
    /// despesa. Para desfazer, <c>POST /api/v1/transactions/{id}/reverse</c>.
    /// </summary>
    [HttpPost("{id:guid}/invoices/{invoiceId:guid}/payments")]
    [ProducesResponseType<TransactionResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> PayInvoice(
        Guid id, Guid invoiceId, PayCardInvoiceRequest request, CancellationToken cancellationToken)
    {
        var payment = await invoices.PayAsync(id, invoiceId, request, cancellationToken);
        return CreatedAtAction(nameof(TransactionsController.Get), "Transactions", new { id = payment.Id }, payment);
    }
}
